using DynamicAi.Application.Prompts;
using FakeItEasy;
using FluentAssertions;
using Microsoft.Extensions.Logging;

namespace DynamicAI.Tests.Unit.Prompts;

/// <summary>
/// Unit tests for PromptTemplateEngine: frontmatter parsing, partial resolution,
/// conditional blocks, variable injection, and placeholder cleanup.
/// </summary>
public class PromptTemplateEngineTests
{
    private readonly PromptTemplateEngine _sut;

    public PromptTemplateEngineTests()
    {
        var logger = A.Fake<ILogger<PromptTemplateEngine>>();
        _sut = new PromptTemplateEngine(logger);
    }

    [Fact]
    public void GetAvailableTemplates_ShouldContainUnifiedMaster()
    {
        var templates = _sut.GetAvailableTemplates();

        templates.Should().Contain("unified_master");
    }

    [Fact]
    public void GetMetadata_UnifiedMaster_ShouldParseFrontmatterAndVariables()
    {
        var metadata = _sut.GetMetadata("unified_master");

        metadata.Name.Should().Be("unified_master");
        metadata.Version.Should().Be("1.0");
        metadata.Model.Should().Be("gemini-3.5-flash-lite");
        metadata.Variables.Should().Contain(v => v.Name == "user_question" && !v.IsRequired);
        metadata.Variables.Should().NotContain(v => v.Name == "previous_sql");
        metadata.Variables.Should().Contain(v => v.Name == "company_id" && v.IsRequired);
        metadata.Variables.Should().Contain(v => v.Name == "current_date" && v.IsRequired);
        metadata.Variables.Should().Contain(v => v.Name == "current_year" && v.IsRequired);
        metadata.Variables.Should().Contain(v => v.Name == "current_month_start" && !v.IsRequired);
        metadata.Variables.Should().Contain(v => v.Name == "next_month_start" && !v.IsRequired);
        metadata.Variables.Should().Contain(v => v.Name == "prev_month_start" && !v.IsRequired);
        metadata.Variables.Should().Contain(v => v.Name == "current_year_start" && !v.IsRequired);
        metadata.Variables.Should().Contain(v => v.Name == "tail_condition" && !v.IsRequired);
        metadata.Variables.Should().Contain(v => v.Name == "page_attributes_details_listsetups" && !v.IsRequired);
    }

    [Fact]
    public async Task RenderAsync_UnifiedMaster_ShouldResolvePartialsAndInjectRequiredVariables()
    {
        var variables = new Dictionary<string, object>
        {
            ["user_question"] = "عايز بيانات العميل لولو",
            ["company_id"] = 1,
            ["current_date"] = "2026-11-23",
            ["current_year"] = "2026",
            ["conversation_history"] = "[Turn 1] User: هات الفواتير"
        };

        var rendered = await _sut.RenderAsync("unified_master", variables);

        rendered.Should().Contain("Today's date is: 2026-11-23 (Year: 2026)");
        rendered.Should().Contain("JSON SCHEMA:");
        rendered.Should().Contain("## SECTION A: SQL GENERATION RULES");
        rendered.Should().Contain("## REQUEST CONTEXT");
        rendered.Should().Contain("CompanyId: 1");
        rendered.Should().Contain("NEVER hardcode this number in SQL");
        rendered.Should().Contain("history_action");
        rendered.Should().Contain("WRAP_PREVIOUS");
        rendered.Should().Contain("preserve all active WHERE filter conditions from [Turn 1]");
        rendered.Should().Contain("قارنلي الفواتير");
        rendered.Should().NotContain("Q: عايز بيانات العميل لولو");
        rendered.Should().NotContain("{{user_question}}");

        // Phase 0B.5 rules verification
        rendered.Should().Contain("RULE 2");
        rendered.Should().Contain("CreateBy");
        rendered.Should().Contain("ModifyBy");
        rendered.Should().Contain("ContractDate");
        rendered.Should().Contain("IsCompany=FALSE");
        rendered.Should().Contain("intent='Chat'");
        rendered.Should().Contain("PREVIOUS TURNS (most recent first; [Turn 1] is the latest query):");

        rendered.Should().NotContain("{{> ");
        rendered.Should().NotContain("{{company_id}}");
        rendered.Should().NotContain("{{current_date}}");
        rendered.Should().NotContain("{{current_year}}");
        rendered.Should().NotContain("{{#if");
        rendered.Should().NotContain("{{/if}}");
    }

    [Fact]
    public async Task RenderAsync_UnifiedMaster_ShouldIncludeOptionalConditionalSectionsOnlyWhenProvided()
    {
        var withoutOptionals = await _sut.RenderAsync("unified_master", new Dictionary<string, object>
        {
            ["user_question"] = "test",
            ["company_id"] = 1,
            ["current_date"] = "2026-11-23",
            ["current_year"] = "2026"
        });

        withoutOptionals.Should().NotContain("### MANDATORY SYSTEM FILTER (TailCondition)");
        withoutOptionals.Should().NotContain("### PAGE ATTRIBUTES, DETAILS & LISTSETUPS");
        withoutOptionals.Should().NotContain("### BUSINESS RULES (Must be included)");
        withoutOptionals.Should().NotContain("Calendar Month Boundaries:");

        var withOptionals = await _sut.RenderAsync("unified_master", new Dictionary<string, object>
        {
            ["user_question"] = "test",
            ["company_id"] = 1,
            ["current_date"] = "2026-11-23",
            ["current_year"] = "2026",
            ["current_month_start"] = "2026-11-01",
            ["next_month_start"] = "2026-12-01",
            ["prev_month_start"] = "2026-10-01",
            ["current_year_start"] = "2026-01-01",
            ["page_attributes_details_listsetups"] = "PageId=244 | PageName=فواتير المبيعات",
            ["tail_condition"] = "MANDATORY FILTERS: TM.IsResale = 0",
            ["business_rules"] = "• Always filter active records"
        });

        withOptionals.Should().Contain("### MANDATORY SYSTEM FILTER (TailCondition)");
        withOptionals.Should().Contain("MANDATORY FILTERS: TM.IsResale = 0");
        withOptionals.Should().Contain("### PAGE ATTRIBUTES, DETAILS & LISTSETUPS");
        withOptionals.Should().Contain("PageId=244 | PageName=فواتير المبيعات");
        withOptionals.Should().Contain("### BUSINESS RULES (Must be included)");
        withOptionals.Should().Contain("• Always filter active records");
        withOptionals.Should().Contain("Calendar Month Boundaries:");
        withOptionals.Should().Contain(">= '2026-11-01' AND < '2026-12-01'");
        withOptionals.Should().Contain(">= '2026-10-01' AND < '2026-11-01'");
        withOptionals.Should().Contain("'2026-01-01'");
        withOptionals.Should().Contain("history_action");
    }

    [Fact]
    public async Task RenderAsync_NonExistentTemplate_ShouldThrowFileNotFoundException()
    {
        var act = async () => await _sut.RenderAsync("missing_template_xyz", new Dictionary<string, object>());

        await act.Should().ThrowAsync<FileNotFoundException>();
    }
}
