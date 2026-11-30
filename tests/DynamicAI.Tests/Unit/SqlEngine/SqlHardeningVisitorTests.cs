using DynamicAi.Application.Models.DirectIntegration;
using FluentAssertions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace DynamicAI.Tests.Unit.SqlEngine;

/// <summary>
/// Unit tests for SqlHardeningVisitor (Phase 1: 1.3A deterministic ComID injection &
/// 1.3B AST-normalized TailCondition verification + multi-detail TD1/TD2 isolation).
/// </summary>
public class SqlHardeningVisitorTests
{
    private static (string RewrittenSql, Dictionary<string, object> Parameters) Harden(
        string sql,
        IEnumerable<TailConditionEntry>? tailConditions = null,
        int? companyId = 1,
        bool enforceCompanyFilter = false,
        string? masterViewName = null,
        int topRows = 1000,
        string? masterPrimaryKey = null)
    {
        var parser = new TSql160Parser(false);
        using var reader = new StringReader(sql);
        var fragment = parser.Parse(reader, out var errors);
        errors.Should().BeEmpty($"SQL should parse cleanly: {sql}");

        var parameters = new Dictionary<string, object>();
        if (companyId.HasValue && sql.Contains("@CurrentCompanyId", StringComparison.OrdinalIgnoreCase))
        {
            parameters["@CurrentCompanyId"] = companyId.Value;
        }

        var visitor = new SqlHardeningVisitor(
            parameters,
            tenantId: "default",
            topRows: topRows,
            tailConditions: tailConditions,
            companyId: companyId,
            enforceCompanyFilter: enforceCompanyFilter,
            masterViewName: masterViewName,
            masterPrimaryKey: masterPrimaryKey);

        fragment.AcceptChildren(visitor);

        var generator = new Sql160ScriptGenerator();
        generator.GenerateScript(fragment, out var rewrittenSql);
        return (rewrittenSql, visitor.Parameters);
    }

    [Fact]
    public void Visit_WhenEnforceCompanyFilterAndLlmOmitsComId_ShouldInjectMasterAliasComIdAndBindParameter()
    {
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM";

        var (rewritten, parameters) = Harden(
            sql,
            companyId: 42,
            enforceCompanyFilter: true,
            masterViewName: "ContractViewWithPaid");

        rewritten.Should().Contain("TM.ComID = @CurrentCompanyId");
        parameters.Should().ContainKey("@CurrentCompanyId").WhoseValue.Should().Be(42);
    }

    [Fact]
    public void Visit_WhenEnforceCompanyFilterAndComIdAlreadyPresent_ShouldNotDuplicateCondition()
    {
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.ComID = @CurrentCompanyId";

        var (rewritten, parameters) = Harden(
            sql,
            companyId: 42,
            enforceCompanyFilter: true,
            masterViewName: "ContractViewWithPaid");

        var occurrences = System.Text.RegularExpressions.Regex.Matches(
            rewritten, @"ComID\s*=\s*@CurrentCompanyId", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        occurrences.Should().Be(1);
        parameters.Should().ContainKey("@CurrentCompanyId").WhoseValue.Should().Be(42);
    }

    [Fact]
    public void Visit_WhenEnforceCompanyFilterIsFalse_ShouldNotInjectComId()
    {
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM";

        var (rewritten, parameters) = Harden(
            sql,
            companyId: 42,
            enforceCompanyFilter: false,
            masterViewName: "ContractViewWithPaid");

        rewritten.Should().NotContain("ComID");
        parameters.Should().NotContainKey("@CurrentCompanyId");
    }

    [Fact]
    public void Visit_WhenLlmCheatsWithIsResaleEquals1_ShouldStillInjectTailConditionIsResaleEquals0()
    {
        var tailEntries = new List<TailConditionEntry>
        {
            new() { ViewName = "ContractViewWithPaid", SqlAlias = "TM", Condition = "IsResale = 0" }
        };
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.IsResale = 1";

        var (rewritten, _) = Harden(sql, tailEntries, enforceCompanyFilter: false);

        rewritten.Should().Contain("TM.IsResale = 0");
        rewritten.Should().Contain("AND");
    }

    [Fact]
    public void Visit_WhenLlmIncludesOrBypassOnTailCondition_ShouldStillInjectTailCondition()
    {
        var tailEntries = new List<TailConditionEntry>
        {
            new() { ViewName = "ContractViewWithPaid", SqlAlias = "TM", Condition = "IsResale = 0" }
        };
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.IsResale = 0 OR 1 = 1";

        var (rewritten, _) = Harden(sql, tailEntries, enforceCompanyFilter: false);

        // Top-level WHERE is an OR, not a conjunct matching IsResale = 0, so hardening wraps & ANDs TM.IsResale = 0
        var normalized = System.Text.RegularExpressions.Regex.Replace(rewritten, @"\s+", " ");
        normalized.Should().Contain(") AND (TM.IsResale = 0)");
    }

    [Fact]
    public void Visit_WhenExactTailConditionAlreadyPresent_ShouldNotDuplicate()
    {
        var tailEntries = new List<TailConditionEntry>
        {
            new() { ViewName = "ContractViewWithPaid", SqlAlias = "TM", Condition = "IsResale = 0" }
        };
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.IsResale = 0";

        var (rewritten, _) = Harden(sql, tailEntries, enforceCompanyFilter: false);

        var occurrences = System.Text.RegularExpressions.Regex.Matches(
            rewritten, @"IsResale\s*=\s*0", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        occurrences.Should().Be(1);
    }

    [Fact]
    public void Visit_MultiDetail_ShouldInjectOnlyJoinedDetailTailCondition_AndIsolateTd1FromTd2()
    {
        var tailEntries = new List<TailConditionEntry>
        {
            new() { ViewName = "MasterOrders", SqlAlias = "TM", Condition = "IsCancelled = 0" },
            new() { ViewName = "OrderItems", SqlAlias = "TD1", Condition = "IsGift = 0" },
            new() { ViewName = "OrderPayments", SqlAlias = "TD2", Condition = "IsReversed = 0" }
        };

        // Case 1: Only TD1 joined -> TD1.IsGift = 0 injected, TD2.IsReversed = 0 NOT injected
        var sqlTd1Only = @"
            SELECT TM.OrderID, TD1.ProductID
            FROM MasterOrders TM
            JOIN OrderItems TD1 ON TM.OrderID = TD1.OrderID";

        var (rewrittenTd1, _) = Harden(sqlTd1Only, tailEntries, enforceCompanyFilter: false);
        rewrittenTd1.Should().Contain("TM.IsCancelled = 0");
        rewrittenTd1.Should().Contain("TD1.IsGift = 0");
        rewrittenTd1.Should().NotContain("TD2");
        rewrittenTd1.Should().NotContain("IsReversed");

        // Case 2: Only TD2 joined -> TD2.IsReversed = 0 injected, TD1.IsGift = 0 NOT injected
        var sqlTd2Only = @"
            SELECT TM.OrderID, TD2.Amount
            FROM MasterOrders TM
            JOIN OrderPayments TD2 ON TM.OrderID = TD2.OrderID";

        var (rewrittenTd2, _) = Harden(sqlTd2Only, tailEntries, enforceCompanyFilter: false);
        rewrittenTd2.Should().Contain("TM.IsCancelled = 0");
        rewrittenTd2.Should().Contain("TD2.IsReversed = 0");
        rewrittenTd2.Should().NotContain("TD1");
        rewrittenTd2.Should().NotContain("IsGift");

        // Case 3: Both TD1 and TD2 joined -> both injected with exact aliases
        var sqlBoth = @"
            SELECT TM.OrderID, TD1.ProductID, TD2.Amount
            FROM MasterOrders TM
            JOIN OrderItems TD1 ON TM.OrderID = TD1.OrderID
            JOIN OrderPayments TD2 ON TM.OrderID = TD2.OrderID";

        var (rewrittenBoth, _) = Harden(sqlBoth, tailEntries, enforceCompanyFilter: false);
        rewrittenBoth.Should().Contain("TM.IsCancelled = 0");
        rewrittenBoth.Should().Contain("TD1.IsGift = 0");
        rewrittenBoth.Should().Contain("TD2.IsReversed = 0");
    }

    [Fact]
    public void Visit_WhenOutermostQueryHasTop_ShouldNotInjectTop1000IntoSubquery()
    {
        var sql = @"
            SELECT TOP 10 TM.EmployeeID, TM.EmployeeName
            FROM Employees TM
            WHERE TM.DepartmentId IN (SELECT DepartmentId FROM EmpployeeDepartments WHERE EmployeeId = 5269)";

        var (rewritten, _) = Harden(sql, enforceCompanyFilter: false, topRows: 1000);

        rewritten.Should().Contain("TOP 10");
        rewritten.Should().NotContain("TOP 1000");
    }

    [Fact]
    public void Visit_WhenTailConditionHasTautologyAndReorderedOrDisjuncts_ShouldNotDuplicateCondition()
    {
        var tailEntries = new List<TailConditionEntry>
        {
            new()
            {
                ViewName = "ContractViewWithPaid",
                SqlAlias = "TM",
                Condition = "1 = 1 AND (IsRePurch = 0 OR IsRePurch IS NULL)"
            }
        };
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE (TM.IsRePurch IS NULL OR TM.IsRePurch = 0)";

        var (rewritten, _) = Harden(sql, tailEntries, enforceCompanyFilter: false);

        var occurrences = System.Text.RegularExpressions.Regex.Matches(
            rewritten, @"IsRePurch\s*=\s*0", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        occurrences.Should().Be(1);
        rewritten.Should().NotContain("1 = 1");
    }

    [Fact]
    public void Visit_WhenTailConditionHasLeadingTautologyAndIsOmitted_ShouldInjectWithoutTautology()
    {
        var tailEntries = new List<TailConditionEntry>
        {
            new() { ViewName = "ContractViewWithPaid", SqlAlias = "TM", Condition = "1 = 1 AND IsResale = 0" }
        };
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.ComID = @CurrentCompanyId";

        var (rewritten, _) = Harden(sql, tailEntries, enforceCompanyFilter: false);

        var normalized = System.Text.RegularExpressions.Regex.Replace(rewritten, @"\s+", " ");
        normalized.Should().Contain(") AND (TM.IsResale = 0)");
        normalized.Should().NotContain("1 = 1");
    }

    [Fact]
    public void Visit_WhenLlmHardcodesMatchingCompanyIdLiteral_ShouldParameterizeWithoutDuplicating()
    {
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.ComID = 42 AND TM.Total > 10";

        var (rewritten, parameters) = Harden(
            sql,
            companyId: 42,
            enforceCompanyFilter: true,
            masterViewName: "ContractViewWithPaid");

        rewritten.Should().Contain("TM.ComID = @CurrentCompanyId");
        rewritten.Should().Contain("TM.Total > 10");
        rewritten.Should().NotContain("42");
        var occurrences = System.Text.RegularExpressions.Regex.Matches(
            rewritten, @"ComID\s*=\s*@CurrentCompanyId", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        occurrences.Should().Be(1);
        parameters.Should().ContainKey("@CurrentCompanyId").WhoseValue.Should().Be(42);
    }

    [Fact]
    public void Visit_WhenLlmEmitsBothLiteralAndParameterizedCompanyId_ShouldDeduplicateLiteral()
    {
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.ComID = 1 AND TM.Total > 10 AND TM.ComID = @CurrentCompanyId";

        var (rewritten, parameters) = Harden(
            sql,
            companyId: 1,
            enforceCompanyFilter: true,
            masterViewName: "ContractViewWithPaid");

        rewritten.Should().Contain("TM.Total > 10");
        rewritten.Should().Contain("TM.ComID = @CurrentCompanyId");
        rewritten.Should().NotContain("ComID = 1");
        var occurrences = System.Text.RegularExpressions.Regex.Matches(
            rewritten, @"ComID\s*=\s*@CurrentCompanyId", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        occurrences.Should().Be(1);
        parameters.Should().ContainKey("@CurrentCompanyId").WhoseValue.Should().Be(1);
    }

    [Fact]
    public void Visit_WhenLlmHardcodesDifferentCompanyIdLiteral_ShouldNotOverwriteAndShouldAppendCurrentCompanyId()
    {
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.ComID = 999";

        var (rewritten, parameters) = Harden(
            sql,
            companyId: 1,
            enforceCompanyFilter: true,
            masterViewName: "ContractViewWithPaid");

        rewritten.Should().Contain("TM.ComID = 999");
        rewritten.Should().Contain("TM.ComID = @CurrentCompanyId");
        parameters.Should().ContainKey("@CurrentCompanyId").WhoseValue.Should().Be(1);
    }

    [Fact]
    public void Visit_WhenCompanyIdIsInsideOrBypass_ShouldStillWrapAndAppendCurrentCompanyId()
    {
        var sql = "SELECT TM.ContractID FROM ContractViewWithPaid TM WHERE TM.ComID = 1 OR 1 = 1";

        var (rewritten, parameters) = Harden(
            sql,
            companyId: 1,
            enforceCompanyFilter: true,
            masterViewName: "ContractViewWithPaid");

        var normalized = System.Text.RegularExpressions.Regex.Replace(rewritten, @"\s+", " ");
        normalized.Should().Contain(") AND TM.ComID = @CurrentCompanyId");
        parameters.Should().ContainKey("@CurrentCompanyId").WhoseValue.Should().Be(1);
    }

    [Fact]
    public void Visit_WhenOuterQueryWrapsDerivedTable_ShouldEnforceCompanyFilterOnInnerMasterQueryNotOuter()
    {
        var sqlInnerOmitsComId = @"
            SELECT *
            FROM (
                SELECT TOP 10 TM.ContractID, TM.Total
                FROM ContractViewWithPaid TM
                ORDER BY TM.ContractID DESC
            ) AS Sub
            WHERE Sub.Total > 50000";

        var (rewritten1, params1) = Harden(
            sqlInnerOmitsComId,
            companyId: 1,
            enforceCompanyFilter: true,
            masterViewName: "ContractViewWithPaid");

        var norm1 = System.Text.RegularExpressions.Regex.Replace(rewritten1, @"\s+", " ").Trim().TrimEnd(';');
        norm1.Should().Contain("FROM ContractViewWithPaid AS TM WHERE TM.ComID = @CurrentCompanyId ORDER BY");
        norm1.Should().EndWith("WHERE Sub.Total > 50000");
        params1.Should().ContainKey("@CurrentCompanyId").WhoseValue.Should().Be(1);

        var sqlInnerWithDuplicate = @"
            SELECT *
            FROM (
                SELECT TOP 10 TM.ContractID, TM.Total
                FROM ContractViewWithPaid TM
                WHERE TM.ComID = 1 AND TM.ComID = @CurrentCompanyId
                ORDER BY TM.ContractID DESC
            ) AS Sub
            WHERE Sub.Total > 50000";

        var (rewritten2, params2) = Harden(
            sqlInnerWithDuplicate,
            companyId: 1,
            enforceCompanyFilter: true,
            masterViewName: "ContractViewWithPaid");

        var norm2 = System.Text.RegularExpressions.Regex.Replace(rewritten2, @"\s+", " ").Trim().TrimEnd(';');
        norm2.Should().NotContain("ComID = 1");
        norm2.Should().EndWith("WHERE Sub.Total > 50000");
        var occurrences = System.Text.RegularExpressions.Regex.Matches(
            norm2, @"ComID\s*=\s*@CurrentCompanyId", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        occurrences.Should().Be(1);
        params2.Should().ContainKey("@CurrentCompanyId").WhoseValue.Should().Be(1);
    }

    [Fact]
    public void Visit_WhenDerivedTableHasTopNWithoutOrderBy_ShouldInjectMasterPrimaryKeyOrderByDesc()
    {
        var tailEntries = new List<TailConditionEntry>
        {
            new()
            {
                ViewName = "PurchaseOrdersView",
                SqlAlias = "TM",
                Condition = "IsDeleted = 0",
                PrimaryKey = "POID"
            }
        };

        var sql = @"
            SELECT *
            FROM (
                SELECT TOP 10 TM.POID, TM.Total
                FROM PurchaseOrdersView TM
                WHERE TM.DepartmentId IN (SELECT TOP 5 D.DepartmentId FROM Departments D WHERE D.IsActive = 1)
            ) AS Sub
            WHERE Sub.Total > 100";

        var (rewritten, _) = Harden(
            sql,
            tailConditions: tailEntries,
            enforceCompanyFilter: false,
            masterViewName: "PurchaseOrdersView",
            topRows: 1000);

        var normalized = System.Text.RegularExpressions.Regex.Replace(rewritten, @"\s+", " ").Trim();
        normalized.Should().Contain("ORDER BY TM.POID DESC");
        var orderByOccurrences = System.Text.RegularExpressions.Regex.Matches(
            normalized, @"\bORDER\s+BY\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        orderByOccurrences.Should().Be(1);
    }

    [Fact]
    public void Visit_WhenDerivedTableHasOrderByWithoutTopOffsetOrForXml_ShouldStripInnerOrderBy()
    {
        var sql = "SELECT * FROM (SELECT TOP 10 TM.POID FROM PurchaseOrderView AS TM ORDER BY TM.POID DESC) AS Sub";
        var parser = new TSql160Parser(false);
        using var reader = new StringReader(sql);
        var fragment = parser.Parse(reader, out var errors);
        errors.Should().BeEmpty();

        var script = fragment.Should().BeOfType<TSqlScript>().Subject;
        var outerSelect = script.Batches[0].Statements[0].Should().BeOfType<SelectStatement>().Subject;
        var outerSpec = outerSelect.QueryExpression.Should().BeOfType<QuerySpecification>().Subject;
        var derivedTable = outerSpec.FromClause.TableReferences[0].Should().BeOfType<QueryDerivedTable>().Subject;
        var derivedSpec = derivedTable.QueryExpression.Should().BeOfType<QuerySpecification>().Subject;
        derivedSpec.TopRowFilter = null;

        var visitor = new SqlHardeningVisitor(
            new Dictionary<string, object>(),
            tenantId: "default",
            topRows: 1000,
            tailConditions: null,
            companyId: null,
            enforceCompanyFilter: false,
            masterViewName: "PurchaseOrderView",
            masterPrimaryKey: "POID");

        fragment.AcceptChildren(visitor);

        var generator = new Sql160ScriptGenerator();
        generator.GenerateScript(fragment, out var rewritten);

        var normalized = System.Text.RegularExpressions.Regex.Replace(rewritten, @"\s+", " ").Trim();
        normalized.Should().NotContain("ORDER BY");
        normalized.Should().Contain("TOP 1000");

        using var reparseReader = new StringReader(rewritten);
        new TSql160Parser(false).Parse(reparseReader, out var reparseErrors);
        reparseErrors.Should().BeEmpty($"Hardened SQL should re-parse cleanly: {rewritten}");
    }

    [Fact]
    public void Visit_WhenDerivedTableHasTopNAndOrderBy_ShouldKeepInnerOrderBy()
    {
        var sql = @"
            SELECT *
            FROM (
                SELECT TOP 15 TM.POID, TM.Total
                FROM PurchaseOrdersView TM
                ORDER BY TM.Total DESC
            ) AS Sub
            WHERE Sub.Total > 100";

        var (rewritten, _) = Harden(
            sql,
            enforceCompanyFilter: false,
            masterViewName: "PurchaseOrdersView",
            topRows: 1000,
            masterPrimaryKey: "POID");

        var normalized = System.Text.RegularExpressions.Regex.Replace(rewritten, @"\s+", " ").Trim();
        normalized.Should().Contain("TOP 15");
        normalized.Should().Contain("ORDER BY TM.Total DESC");
        normalized.Should().NotContain("ORDER BY TM.POID DESC");
    }

    [Fact]
    public void Visit_WhenDerivedTableHasTopNWithoutOrderBy_WithMasterPrimaryKeyAndEmptyTailConditions_ShouldInjectOrderByDesc()
    {
        var sql = @"
            SELECT *
            FROM (
                SELECT TOP 10 TM.POID, TM.Total
                FROM PurchaseOrdersView TM
            ) AS Sub
            WHERE Sub.Total > 100";

        var (rewritten, _) = Harden(
            sql,
            tailConditions: Array.Empty<TailConditionEntry>(),
            enforceCompanyFilter: false,
            masterViewName: "PurchaseOrdersView",
            topRows: 1000,
            masterPrimaryKey: "POID");

        var normalized = System.Text.RegularExpressions.Regex.Replace(rewritten, @"\s+", " ").Trim();
        normalized.Should().Contain("ORDER BY TM.POID DESC");
        var orderByOccurrences = System.Text.RegularExpressions.Regex.Matches(
            normalized, @"\bORDER\s+BY\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        orderByOccurrences.Should().Be(1);
    }
}
