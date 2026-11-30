using DynamicAi.Application.Interfaces;
using DynamicAi.Application.Models;
using DynamicAi.Application.Services;
using DynamicAi.Application.Services.Handlers;
using DynamicAi.Domain.Entities;
using FakeItEasy;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DynamicAI.Tests.Unit.Services;

public class PredictionAndHistoryTests
{
    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    [Fact]
    public void BuildConversationHistoryBlock_ShouldRetainClarificationTurns_AndWarnOnCrossPageSqlSlicing()
    {
        var baseTime = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var logger = new CapturingLogger();

        var history = new List<ConversationTurn>
        {
            new()
            {
                PageId = 999,
                Question = "إجمالي المصروفات؟",
                SqlExecuted = "SELECT SUM(Amount) FROM ExpensesView",
                IsRelevantForContext = true,
                CreatedAt = baseTime
            },
            new()
            {
                PageId = 244,
                Question = "هات عقود العميل أحمد",
                SqlExecuted = "SELECT TOP 1000 ContractID FROM ContractViewWithPaid WHERE CustomerName LIKE N'%أحمد%'",
                IsRelevantForContext = true,
                CreatedAt = baseTime.AddMinutes(1)
            },
            new()
            {
                PageId = 244,
                Question = "هل تقصد فواتير عام 2025 أم كل السنوات؟",
                Intent = "Clarification",
                SqlExecuted = null,
                IsRelevantForContext = true,
                CreatedAt = baseTime.AddMinutes(2)
            },
            new()
            {
                PageId = 244,
                Question = "مرحبا",
                SqlExecuted = null,
                IsRelevantForContext = false,
                CreatedAt = baseTime.AddMinutes(3)
            }
        };

        var block = ConversationHistoryFormatter.BuildConversationHistoryBlock(history, currentPageId: 244, logger);

        block.Should().Contain("[Turn 1] Clarification Asked: \"هل تقصد فواتير عام 2025 أم كل السنوات؟\"");
        block.Should().Contain("[Turn 2] Q: \"هات عقود العميل أحمد\"");
        block.Should().Contain("SQL: SELECT ContractID FROM ContractViewWithPaid");
        block.Should().NotContain("ExpensesView");
        block.Should().NotContain("مرحبا");

        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning &&
            e.Message.Contains("HISTORY SLICED", StringComparison.Ordinal) &&
            e.Message.Contains("Removed 1 unrelated prior SQL queries", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GeneratePredictionAsync_ShouldPassPageId_AndComputeMathSummaryFromCurrentDataInsteadOfSample()
    {
        var llmClient = A.Fake<ILlmClient>();
        var usageTracker = A.Fake<ILlmUsageTracker>();
        var contextService = A.Fake<IConversationContextService>();
        var logger = A.Fake<ILogger<PredictionService>>();

        LlmRequest? capturedRequest = null;
        A.CallTo(() => llmClient.GenerateAsync(A<LlmRequest>._, A<CancellationToken>._))
            .Invokes(call => capturedRequest = call.GetArgument<LlmRequest>(0))
            .Returns(Task.FromResult(new LlmResponse("التوقع: 220", 100, 30, 0, "gemini-flash")));

        A.CallTo(() => contextService.GetRecentContextAsync("sess-p", 3, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>
            {
                new()
                {
                    PageId = 244,
                    Question = "المبيعات الشهرية",
                    ResultSampleJson = "[{\"Sales\":10},{\"Sales\":20},{\"Sales\":30}]",
                    CreatedAt = DateTime.UtcNow
                }
            }));

        var currentData = new List<dynamic>
        {
            new { Month = 1, Sales = 100m },
            new { Month = 2, Sales = 120m },
            new { Month = 3, Sales = 140m },
            new { Month = 4, Sales = 160m },
            new { Month = 5, Sales = 180m },
            new { Month = 6, Sales = 200m }
        };

        var sut = new PredictionService(llmClient, usageTracker, contextService, logger);

        var result = await sut.GeneratePredictionAsync(
            "توقع مبيعات الشهر القادم",
            "sess-p",
            tenantId: "default",
            companyId: 5,
            queryLogId: Guid.NewGuid(),
            pageId: 244,
            currentData: currentData);

        result.Should().Be("التوقع: 220");

        A.CallTo(() => contextService.GetRecentContextAsync("sess-p", 3, 244, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        capturedRequest.Should().NotBeNull();
        capturedRequest!.SystemPrompt.Should().Contain("[VERIFIED_MATH_SUMMARY]");
        capturedRequest.SystemPrompt.Should().Contain("Count=6 | Mean=150 | Min=100 | Max=200");
        capturedRequest.SystemPrompt.Should().Contain("NextPeriodForecast=220");
        capturedRequest.SystemPrompt.Should().Contain("ConfidenceLevel=High");
    }

    [Fact]
    public async Task GeneratePredictionAsync_WhenCurrentDataIsNull_ShouldFallbackToNewestTurnFirst()
    {
        var llmClient = A.Fake<ILlmClient>();
        var usageTracker = A.Fake<ILlmUsageTracker>();
        var contextService = A.Fake<IConversationContextService>();
        var logger = A.Fake<ILogger<PredictionService>>();

        LlmRequest? capturedRequest = null;
        A.CallTo(() => llmClient.GenerateAsync(A<LlmRequest>._, A<CancellationToken>._))
            .Invokes(call => capturedRequest = call.GetArgument<LlmRequest>(0))
            .Returns(Task.FromResult(new LlmResponse("Forecast: 500", 90, 20, 0, "gemini-flash")));

        var olderTurn = new ConversationTurn
        {
            PageId = 244,
            Question = "Old turn",
            ResultSampleJson = "[{\"Sales\":10},{\"Sales\":20}]",
            CreatedAt = DateTime.UtcNow.AddMinutes(-10)
        };
        var newestTurn = new ConversationTurn
        {
            PageId = 244,
            Question = "Newest turn",
            ResultSampleJson = "[{\"Sales\":100},{\"Sales\":200},{\"Sales\":300},{\"Sales\":400}]",
            CreatedAt = DateTime.UtcNow
        };

        A.CallTo(() => contextService.GetRecentContextAsync("sess-fallback", 3, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn> { olderTurn, newestTurn }));

        var sut = new PredictionService(llmClient, usageTracker, contextService, logger);

        await sut.GeneratePredictionAsync(
            "Predict next month",
            "sess-fallback",
            pageId: 244,
            currentData: null);

        capturedRequest.Should().NotBeNull();
        capturedRequest!.SystemPrompt.Should().Contain("[VERIFIED_MATH_SUMMARY]");
        capturedRequest.SystemPrompt.Should().Contain("Count=4 | Mean=250 | Min=100 | Max=400");
        capturedRequest.SystemPrompt.Should().Contain("NextPeriodForecast=500");
    }

    [Fact]
    public async Task GeneratePredictionWithUsageAsync_ShouldReturnTokensAndCapturedCost()
    {
        var llmClient = A.Fake<ILlmClient>();
        var usageTracker = A.Fake<ILlmUsageTracker>();
        var contextService = A.Fake<IConversationContextService>();
        var logger = A.Fake<ILogger<PredictionService>>();

        A.CallTo(() => contextService.GetRecentContextAsync("sess-usage", 3, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>()));

        A.CallTo(() => llmClient.GenerateAsync(A<LlmRequest>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new LlmResponse("التوقع: 300", 120, 45, 30, "gemini-flash")));

        A.CallTo(() => usageTracker.TrackLlmCallAsync(
                LlmOperationType.Prediction,
                A<string>._,
                120,
                45,
                30,
                "default",
                5,
                "gemini-flash",
                A<CancellationToken>._))
            .Returns(Task.FromResult(0.0025m));

        var sut = new PredictionService(llmClient, usageTracker, contextService, logger);

        var result = await sut.GeneratePredictionWithUsageAsync(
            "توقع مبيعات الشهر القادم",
            "sess-usage",
            tenantId: "default",
            companyId: 5,
            queryLogId: Guid.NewGuid(),
            pageId: 244);

        result.Text.Should().Be("التوقع: 300");
        result.InputTokens.Should().Be(120);
        result.OutputTokens.Should().Be(45);
        result.CachedTokens.Should().Be(30);
        result.CostUsd.Should().Be(0.0025m);
    }

    [Fact]
    public void CompressSqlForHistory_ShouldStripTop1000Only_AndPreserveExplicitTopN()
    {
        ConversationHistoryFormatter.CompressSqlForHistory("SELECT TOP 1000 ContractID, Name FROM ContractViewWithPaid")
            .Should().Be("SELECT ContractID, Name FROM ContractViewWithPaid;");

        ConversationHistoryFormatter.CompressSqlForHistory("SELECT TOP 10 ContractID, Name FROM ContractViewWithPaid")
            .Should().Be("SELECT TOP 10 ContractID, Name FROM ContractViewWithPaid;");

        ConversationHistoryFormatter.CompressSqlForHistory("SELECT TOP 5 ContractID FROM ContractViewWithPaid")
            .Should().Be("SELECT TOP 5 ContractID FROM ContractViewWithPaid;");
    }

    [Fact]
    public void BuildConversationHistoryBlock_ShouldIgnoreNonClarificationSqlLessTurns_AndPreserveTop10()
    {
        var baseTime = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        var history = new List<ConversationTurn>
        {
            new()
            {
                PageId = 244,
                Question = "اعرض آخر 10 فواتير",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT TOP 10 ContractID FROM ContractViewWithPaid ORDER BY CreatedAt DESC",
                IsRelevantForContext = true,
                CreatedAt = baseTime
            },
            new()
            {
                PageId = 244,
                Question = "توقع مبيعات الشهر القادم",
                Intent = "Prediction",
                SqlExecuted = null,
                IsRelevantForContext = true,
                CreatedAt = baseTime.AddMinutes(1)
            },
            new()
            {
                PageId = 244,
                Question = "شكراً لك",
                Intent = "Chat",
                SqlExecuted = null,
                IsRelevantForContext = true,
                CreatedAt = baseTime.AddMinutes(2)
            },
            new()
            {
                PageId = 244,
                Question = "سؤال المستخدم: هات الفواتير | سؤال التوضيح: لأي فرع؟",
                Intent = "Clarification",
                SqlExecuted = null,
                IsRelevantForContext = true,
                CreatedAt = baseTime.AddMinutes(3)
            }
        };

        var block = ConversationHistoryFormatter.BuildConversationHistoryBlock(history, currentPageId: 244);

        block.Should().Contain("[Turn 1] Clarification Asked: \"سؤال المستخدم: هات الفواتير | سؤال التوضيح: لأي فرع؟\"");
        block.Should().Contain("[Turn 2] Q: \"اعرض آخر 10 فواتير\"");
        block.Should().Contain("SQL: SELECT TOP 10 ContractID FROM ContractViewWithPaid ORDER BY CreatedAt DESC;");
        block.Should().NotContain("توقع مبيعات الشهر القادم");
        block.Should().NotContain("شكراً لك");
    }

    [Fact]
    public void BuildConversationHistoryBlock_WhenNewStandaloneQueryStartsNewTopic_ShouldSliceOffPriorTopicChain()
    {
        var baseTime = new DateTime(2026, 1, 1, 13, 0, 0, DateTimeKind.Utc);

        var history = new List<ConversationTurn>
        {
            new()
            {
                PageId = 244,
                Question = "اعرض آخر 10 فواتير مشتريات",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT TOP 10 POID, SName, NetTotal FROM PoView ORDER BY POID DESC",
                IsRelevantForContext = true,
                IsFollowUp = false,
                CreatedAt = baseTime
            },
            new()
            {
                PageId = 244,
                Question = "هات منهم اللي فوق 50000",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT * FROM (SELECT TOP 10 POID, SName, NetTotal FROM PoView ORDER BY POID DESC) AS Sub WHERE NetTotal > 50000",
                IsRelevantForContext = true,
                IsFollowUp = true,
                CreatedAt = baseTime.AddMinutes(1)
            },
            new()
            {
                PageId = 244,
                Question = "اعرض عقود العملاء في 2025",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT TOP 1000 ContractID, CustomerName FROM ContractViewWithPaid WHERE YEAR(ContractDate) = 2025",
                IsRelevantForContext = true,
                IsFollowUp = false,
                CreatedAt = baseTime.AddMinutes(2)
            },
            new()
            {
                PageId = 244,
                Question = "رتبهم من الأكبر للأصغر",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT TOP 1000 ContractID, CustomerName FROM ContractViewWithPaid WHERE YEAR(ContractDate) = 2025 ORDER BY ContractID DESC",
                IsRelevantForContext = true,
                IsFollowUp = true,
                CreatedAt = baseTime.AddMinutes(3)
            }
        };

        var block = ConversationHistoryFormatter.BuildConversationHistoryBlock(history, currentPageId: 244);

        block.Should().Contain("[Turn 1] Q: \"رتبهم من الأكبر للأصغر\"");
        block.Should().Contain("[Turn 2] Q: \"اعرض عقود العملاء في 2025\"");
        block.Should().NotContain("اعرض آخر 10 فواتير مشتريات");
        block.Should().NotContain("هات منهم اللي فوق 50000");
        block.Should().NotContain("PoView");
    }

    [Fact]
    public void BuildConversationHistoryBlock_WhenCountFollowUpFollowsRowQuery_ShouldKeepRowQueryAsTurn1()
    {
        var baseTime = new DateTime(2026, 1, 1, 14, 0, 0, DateTimeKind.Utc);

        var history = new List<ConversationTurn>
        {
            new()
            {
                PageId = 244,
                Question = "اعرض آخر 10 فواتير مشتريات",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT TOP 10 POID, SName, NetTotal FROM PoView ORDER BY POID DESC",
                IsRelevantForContext = true,
                IsFollowUp = false,
                CreatedAt = baseTime
            },
            new()
            {
                PageId = 244,
                Question = "كم عددهم؟",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT COUNT(*) AS TotalCount FROM (SELECT TOP 10 POID, SName, NetTotal FROM PoView ORDER BY POID DESC) AS Sub",
                IsRelevantForContext = true,
                IsFollowUp = true,
                CreatedAt = baseTime.AddMinutes(1)
            }
        };

        var block = ConversationHistoryFormatter.BuildConversationHistoryBlock(history, currentPageId: 244);

        block.Should().Contain("[Turn 1] Q: \"اعرض آخر 10 فواتير مشتريات\"");
        block.Should().Contain("SQL: SELECT TOP 10 POID, SName, NetTotal FROM PoView ORDER BY POID DESC;");
        block.Should().NotContain("كم عددهم؟");
        block.Should().NotContain("COUNT(*)");
    }

    [Fact]
    public void BuildConversationHistoryBlock_WhenClarificationIsAnswered_ShouldKeepClarificationAndAnswerInActiveChain()
    {
        var baseTime = new DateTime(2026, 1, 1, 15, 0, 0, DateTimeKind.Utc);

        var history = new List<ConversationTurn>
        {
            new()
            {
                PageId = 244,
                Question = "اعرض عقود العملاء في 2025",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT TOP 1000 ContractID FROM ContractViewWithPaid WHERE YEAR(ContractDate) = 2025",
                IsRelevantForContext = true,
                IsFollowUp = false,
                CreatedAt = baseTime
            },
            new()
            {
                PageId = 244,
                Question = "سؤال المستخدم: هات فواتير المشتريات | سؤال التوضيح: لأي مورد؟",
                Intent = "Clarification",
                SqlExecuted = null,
                IsRelevantForContext = true,
                IsFollowUp = false,
                CreatedAt = baseTime.AddMinutes(1)
            },
            new()
            {
                PageId = 244,
                Question = "المورد حسين",
                Intent = "DirectedIntegration_DataRetrieval",
                SqlExecuted = "SELECT TOP 1000 POID, SName FROM PoView WHERE SName LIKE N'%حسين%'",
                IsRelevantForContext = true,
                IsFollowUp = true,
                CreatedAt = baseTime.AddMinutes(2)
            }
        };

        var block = ConversationHistoryFormatter.BuildConversationHistoryBlock(history, currentPageId: 244);

        block.Should().Contain("[Turn 1] Q: \"المورد حسين\"");
        block.Should().Contain("SQL: SELECT POID, SName FROM PoView WHERE SName LIKE N'%حسين%';");
        block.Should().Contain("[Turn 2] Clarification Asked: \"سؤال المستخدم: هات فواتير المشتريات | سؤال التوضيح: لأي مورد؟\"");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("المبيعات", true)]
    [InlineData("اعرض الفواتير", true)]
    [InlineData("هات منهم اللي فوق 50000", true)]
    [InlineData("اعرض العقود دي فقط", true)]
    [InlineData("فين التوقع بتاع الشهر الجاي", true)]
    [InlineData("لماذا انخفضت المبيعات اليوم", true)]
    [InlineData("Show only those invoices", true)]
    [InlineData("Filter the previous results", true)]
    [InlineData("Why did revenue drop yesterday", true)]
    [InlineData("Do it for all branches", true)]
    [InlineData("اعرض آخر 10 فواتير مشتريات", false)]
    [InlineData("عايز بيانات العميل لولو", false)]
    [InlineData("اعرض أسعار المنتجات العادية اليوم", false)]
    [InlineData("احسب إجمالي المبيعات بسعر الصرف", false)]
    [InlineData("Show top 10 sales invoices for 2025", false)]
    [InlineData("4. رتبهم من الأكبر للأصغر حسب الإجمالي", true)]
    [InlineData("10. رتبهم من الأكبر للأصغر", true)]
    [InlineData("12. كم عددهم؟", true)]
    [InlineData("فين الشهر اللي فات ؟", true)]
    [InlineData("17. طب وبالنسبة للشهر الحالي؟", true)]
    [InlineData(" خليها لأعلى 5 موردين بس", true)]
    public void FollowUpQuestionDetector_ShouldClassifyQuestionsAccurately(string? question, bool expectedIsFollowUp)
    {
        FollowUpQuestionDetector.IsLikelyFollowUp(question).Should().Be(expectedIsFollowUp);
    }

    [Fact]
    public void IsPureScalarCountSql_ShouldDetectScalarCountAndExcludeGroupByOrRowQueries()
    {
        FollowUpQuestionDetector.IsPureScalarCountSql("SELECT COUNT(*) FROM PoView WHERE SName LIKE N'%حسين%'")
            .Should().BeTrue();
        FollowUpQuestionDetector.IsPureScalarCountSql("SELECT COUNT(*) AS TotalCount FROM (SELECT TOP 10 POID FROM PoView ORDER BY POID DESC) AS Sub")
            .Should().BeTrue();
        FollowUpQuestionDetector.IsPureScalarCountSql("SELECT TOP 1 COUNT(POID) AS [RowCount] FROM PoView")
            .Should().BeTrue();

        FollowUpQuestionDetector.IsPureScalarCountSql("SELECT SName, COUNT(*) AS Cnt FROM PoView GROUP BY SName")
            .Should().BeFalse();
        FollowUpQuestionDetector.IsPureScalarCountSql("SELECT COUNT(*) AS Cnt FROM PoView GROUP BY BranchId")
            .Should().BeFalse();
        FollowUpQuestionDetector.IsPureScalarCountSql("SELECT TOP 10 POID, SName FROM PoView ORDER BY POID DESC")
            .Should().BeFalse();
        FollowUpQuestionDetector.IsPureScalarCountSql("")
            .Should().BeFalse();
        FollowUpQuestionDetector.IsPureScalarCountSql(null)
            .Should().BeFalse();
    }

    [Theory]
    [InlineData("SELECT * FROM (SELECT TOP 10 ContractID, TotalOrder FROM ContractViewWithPaid ORDER BY CreatedAt DESC) AS prev ORDER BY TotalOrder DESC", true)]
    [InlineData("SELECT COUNT(*) FROM (\n  SELECT ContractID FROM ContractViewWithPaid\n) t", true)]
    [InlineData("SELECT TOP 10 ContractID, TotalOrder FROM ContractViewWithPaid ORDER BY TotalOrder DESC", false)]
    [InlineData("SELECT ContractID, (SELECT COUNT(*) FROM ContractItems) AS ItemCount FROM ContractViewWithPaid", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void FollowUpQuestionDetector_HasDerivedTableSubquery_ShouldDetectDerivedSubqueries(string? sql, bool expected)
    {
        FollowUpQuestionDetector.HasDerivedTableSubquery(sql).Should().Be(expected);
    }

    [Fact]
    public async Task GeneratePredictionWithUsageAsync_WhenPredictModelConfigured_ShouldPassPredictModelToLlmRequest()
    {
        var llmClient = A.Fake<ILlmClient>();
        var usageTracker = A.Fake<ILlmUsageTracker>();
        var contextService = A.Fake<IConversationContextService>();
        var logger = A.Fake<ILogger<PredictionService>>();

        LlmRequest? capturedRequest = null;
        A.CallTo(() => contextService.GetRecentContextAsync("sess-model", 3, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>()));
        A.CallTo(() => llmClient.GenerateAsync(A<LlmRequest>._, A<CancellationToken>._))
            .Invokes(call => capturedRequest = call.GetArgument<LlmRequest>(0))
            .Returns(Task.FromResult(new LlmResponse("Forecast: 100", 50, 20, 0, "gemini-2.5-pro")));

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gemini:PredictModel"] = "gemini-2.5-pro",
                ["Gemini:ChatModel"] = "gemini-2.5-flash"
            })
            .Build();

        var sut = new PredictionService(llmClient, usageTracker, contextService, logger, configuration: configuration);

        await sut.GeneratePredictionWithUsageAsync("Predict sales", "sess-model", pageId: 244);

        capturedRequest.Should().NotBeNull();
        capturedRequest!.Model.Should().Be("gemini-2.5-pro");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GeneratePredictionWithUsageAsync_WhenPredictModelOmittedOrBlank_ShouldFallbackToChatModel(string? predictModel)
    {
        var llmClient = A.Fake<ILlmClient>();
        var usageTracker = A.Fake<ILlmUsageTracker>();
        var contextService = A.Fake<IConversationContextService>();
        var logger = A.Fake<ILogger<PredictionService>>();

        LlmRequest? capturedRequest = null;
        A.CallTo(() => contextService.GetRecentContextAsync("sess-fallback-model", 3, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>()));
        A.CallTo(() => llmClient.GenerateAsync(A<LlmRequest>._, A<CancellationToken>._))
            .Invokes(call => capturedRequest = call.GetArgument<LlmRequest>(0))
            .Returns(Task.FromResult(new LlmResponse("Forecast: 100", 50, 20, 0, "gemini-2.5-flash")));

        var settings = new Dictionary<string, string?>
        {
            ["Gemini:ChatModel"] = "gemini-2.5-flash"
        };
        if (predictModel != null)
        {
            settings["Gemini:PredictModel"] = predictModel;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var sut = new PredictionService(llmClient, usageTracker, contextService, logger, configuration: configuration);

        await sut.GeneratePredictionWithUsageAsync("Predict sales", "sess-fallback-model", pageId: 244);

        capturedRequest.Should().NotBeNull();
        capturedRequest!.Model.Should().Be("gemini-2.5-flash");
    }
}
