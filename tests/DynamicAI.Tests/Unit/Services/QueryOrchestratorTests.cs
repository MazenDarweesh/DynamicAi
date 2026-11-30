using DynamicAi.Application.Exceptions;
using DynamicAi.Application.Interfaces;
using DynamicAi.Application.Models;
using DynamicAi.Application.Models.DirectIntegration;
using DynamicAi.Application.Services;
using DynamicAi.Domain.Entities;
using FakeItEasy;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DynamicAI.Tests.Unit.Services;

public class QueryOrchestratorTests
{
    private readonly IUnifiedQueryHandler _unifiedHandler;
    private readonly IPredictionService _predictionService;
    private readonly IQueryCacheService _queryCacheService;
    private readonly IConversationContextService _contextService;
    private readonly ILlmUsageTracker _usageTracker;
    private readonly ILogger<QueryOrchestrator> _logger;
    private readonly IServiceScopeFactory _scopeFactory;

    public QueryOrchestratorTests()
    {
        _unifiedHandler = A.Fake<IUnifiedQueryHandler>();
        _predictionService = A.Fake<IPredictionService>();
        _queryCacheService = A.Fake<IQueryCacheService>();
        _contextService = A.Fake<IConversationContextService>();
        _usageTracker = A.Fake<ILlmUsageTracker>();
        _logger = A.Fake<ILogger<QueryOrchestrator>>();
        _scopeFactory = A.Fake<IServiceScopeFactory>();

        A.CallTo(() => _usageTracker.GetSessionSummary()).Returns(new LlmSessionSummary());

        var scope = A.Fake<IServiceScope>();
        var serviceProvider = A.Fake<IServiceProvider>();
        A.CallTo(() => scope.ServiceProvider).Returns(serviceProvider);
        A.CallTo(() => _scopeFactory.CreateScope()).Returns(scope);

        var queryLogRepo = A.Fake<IQueryLogRepository>();
        var feedbackService = A.Fake<IFeedbackService>();
        A.CallTo(() => serviceProvider.GetService(typeof(IQueryLogRepository))).Returns(queryLogRepo);
        A.CallTo(() => serviceProvider.GetService(typeof(IFeedbackService))).Returns(feedbackService);
        A.CallTo(() => serviceProvider.GetService(typeof(IConversationContextService))).Returns(_contextService);
        A.CallTo(() => serviceProvider.GetService(typeof(IQueryCacheService))).Returns(_queryCacheService);

        A.CallTo(() => _contextService.GetRecentContextAsync(A<string>._, A<int>._, A<int?>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>()));
    }

    private QueryOrchestrator CreateSut(bool queryCacheEnabled = true)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Caching:QueryCache:Enabled"] = queryCacheEnabled ? "true" : "false"
            })
            .Build();

        return new QueryOrchestrator(
            _unifiedHandler,
            _predictionService,
            _queryCacheService,
            _contextService,
            _usageTracker,
            _logger,
            config,
            _scopeFactory);
    }

    private static DirectedPageAskRequest CreateSampleRequest(int pageId = 244) => new()
    {
        Question = "عايز بيانات العميل لولو",
        TenantId = "default",
        ComID = 5,
        PageId = pageId,
        SessionId = "sess_1",
        ExplicitContext = new ShippedPageContext
        {
            PageId = pageId,
            PageName = "فواتير المبيعات",
            MasterSetup = new PageMasterSetup
            {
                TableName = "ContractViewWithPaid",
                PrimaryKey = "ContractID"
            }
        }
    };

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldDelegateToUnifiedHandler_WithIsolatedPageContext()
    {
        var sut = CreateSut();
        var request = CreateSampleRequest(244);
        var expected = new QueryExecutionResult
        {
            Data = new List<dynamic>(),
            RewrittenSql = "SELECT TOP 1000 * FROM ContractViewWithPaid",
            Intent = "DataRetrieval",
            PageId = 244
        };

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(null));

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(expected));

        var result = await sut.HandleDirectedPageQueryAsync(request);

        result.Should().BeSameAs(expected);
        A.CallTo(() => _unifiedHandler.HandleAsync(
                request.Question,
                A<IntentHandlerContext>.That.Matches(c =>
                    c.TenantId == "default"
                    && c.CompanyId == 5
                    && c.ExplicitPageId == 244
                    && c.InjectedContext == request.ExplicitContext),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldPopulateCachedFields_WhenCacheHits()
    {
        var sut = CreateSut(queryCacheEnabled: true);
        var request = CreateSampleRequest(244);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(new CachedQueryResult
            {
                CacheId = "cache-123",
                Sql = "SELECT TOP 10 * FROM ContractViewWithPaid",
                OriginalQuestion = request.Question,
                PageId = 244,
                Score = 1.0f,
                Intent = "DataRetrieval"
            }));

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                IsCached = true,
                CacheId = "cache-123",
                RewrittenSql = "SELECT TOP 10 * FROM ContractViewWithPaid",
                Intent = "DataRetrieval"
            }));

        var result = await sut.HandleDirectedPageQueryAsync(request);

        result.IsCached.Should().BeTrue();
        A.CallTo(() => _unifiedHandler.HandleAsync(
                request.Question,
                A<IntentHandlerContext>.That.Matches(c =>
                    c.CachedCacheId == "cache-123"
                    && c.CachedSql == "SELECT TOP 10 * FROM ContractViewWithPaid"
                    && c.CachedPageId == 244),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldSkipCacheLookup_WhenCachingDisabled()
    {
        var sut = CreateSut(queryCacheEnabled: false);
        var request = CreateSampleRequest(244);

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult { Intent = "DataRetrieval" }));

        await sut.HandleDirectedPageQueryAsync(request);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(A<string>._, A<string>._, A<int>._, A<int?>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldSkipCacheLookupAndStore_WhenConversationHistoryIsNonEmpty()
    {
        var sut = CreateSut(queryCacheEnabled: true);
        var request = CreateSampleRequest(244);
        request.Question = "هات منهم اللي فوق 50000";
        var saveTurnDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        A.CallTo(() => _contextService.GetRecentContextAsync("sess_1", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SessionId = "sess_1",
                    Question = "فواتير العميل أحمد",
                    Intent = "DirectedIntegration_DataRetrieval",
                    SqlExecuted = "SELECT TOP 1000 TM.ContractID FROM ContractViewWithPaid TM",
                    PageId = 244
                }
            }));

        A.CallTo(() => _contextService.SaveTurnAsync(
                A<string>._, A<string>._, A<string>._, A<string?>._, A<IEnumerable<dynamic>?>._, A<int?>._, A<CancellationToken>._, A<bool?>._))
            .Invokes(() => saveTurnDone.TrySetResult(true))
            .Returns(Task.CompletedTask);

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                Data = new List<dynamic> { new { ContractID = 1 } },
                RewrittenSql = "SELECT TOP 1000 TM.ContractID FROM ContractViewWithPaid TM",
                Intent = "DataRetrieval",
                IsFollowUp = true,
                PageId = 244
            }));

        var result = await sut.HandleDirectedPageQueryAsync(request);

        result.IsCached.Should().BeFalse();

        var completed = await Task.WhenAny(saveTurnDone.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(saveTurnDone.Task);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(A<string>._, A<string>._, A<int>._, A<int?>._, A<CancellationToken>._))
            .MustNotHaveHappened();

        A.CallTo(() => _queryCacheService.StoreCachedSqlAsync(
                A<Guid>._, A<string>._, A<string>._, A<int>._, A<string>._, A<int>._, A<string>._, A<CancellationToken>._))
            .MustNotHaveHappened();

        A.CallTo(() => _unifiedHandler.HandleAsync(
                request.Question,
                A<IntentHandlerContext>.That.Matches(c => c.ConversationHistory != null && c.ConversationHistory.Count == 1),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldAllowCacheLookupAndStore_WhenQuestionIsStandaloneDespiteActiveHistory()
    {
        var sut = CreateSut(queryCacheEnabled: true);
        var request = CreateSampleRequest(244);
        request.Question = "اعرض آخر 10 فواتير مشتريات";

        var storeDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        A.CallTo(() => _contextService.GetRecentContextAsync("sess_1", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SessionId = "sess_1",
                    Question = "فواتير العميل أحمد",
                    Intent = "DirectedIntegration_DataRetrieval",
                    SqlExecuted = "SELECT TOP 1000 TM.ContractID FROM ContractViewWithPaid TM",
                    PageId = 244
                }
            }));

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(null));

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                Data = new List<dynamic> { new { ContractID = 1 } },
                RewrittenSql = "SELECT TOP 10 TM.ContractID FROM ContractViewWithPaid TM",
                Intent = "DataRetrieval",
                PageId = 244
            }));

        A.CallTo(() => _queryCacheService.StoreCachedSqlAsync(
                A<Guid>._, request.Question, A<string>._, 244, "default", 5, A<string>._, A<CancellationToken>._))
            .Invokes(call => storeDone.TrySetResult(call.GetArgument<string>(6)!))
            .Returns(Task.FromResult("cache-new"));

        await sut.HandleDirectedPageQueryAsync(request);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 5, 244, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        var completed = await Task.WhenAny(storeDone.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(storeDone.Task);
        (await storeDone.Task).Should().Be("DataRetrieval");
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldHitCache_WhenQuestionIsStandaloneDespiteActiveHistory_AndSaveTurnOnCacheHit()
    {
        var sut = CreateSut(queryCacheEnabled: true);
        var request = CreateSampleRequest(244);
        request.Question = "اعرض آخر 10 فواتير مشتريات";

        var saveTurnTcs = new TaskCompletionSource<(string SessionId, string Question, string Intent, string? Sql)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        A.CallTo(() => _contextService.GetRecentContextAsync("sess_1", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SessionId = "sess_1",
                    Question = "فواتير العميل أحمد",
                    Intent = "DirectedIntegration_DataRetrieval",
                    SqlExecuted = "SELECT TOP 1000 TM.ContractID FROM ContractViewWithPaid TM",
                    PageId = 244
                }
            }));

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(new CachedQueryResult
            {
                CacheId = "cache-hit-standalone",
                Sql = "SELECT TOP 10 TM.ContractID FROM ContractViewWithPaid TM",
                OriginalQuestion = request.Question,
                PageId = 244,
                Score = 1.0f,
                Intent = "DataRetrieval"
            }));

        var rows = new List<dynamic> { new { ContractID = 10 } };
        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                IsCached = true,
                CacheId = "cache-hit-standalone",
                RewrittenSql = "SELECT TOP 10 TM.ContractID FROM ContractViewWithPaid TM",
                Data = rows,
                Intent = "DataRetrieval",
                PageId = 244
            }));

        A.CallTo(() => _contextService.SaveTurnAsync(
                A<string>._, A<string>._, A<string>._, A<string?>._, A<IEnumerable<dynamic>?>._, A<int?>._, A<CancellationToken>._, A<bool?>._))
            .Invokes(call => saveTurnTcs.TrySetResult((
                call.GetArgument<string>(0)!,
                call.GetArgument<string>(1)!,
                call.GetArgument<string>(2)!,
                call.GetArgument<string?>(3))))
            .Returns(Task.CompletedTask);

        var result = await sut.HandleDirectedPageQueryAsync(request);

        result.IsCached.Should().BeTrue();
        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 5, 244, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        var completed = await Task.WhenAny(saveTurnTcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(saveTurnTcs.Task);

        var savedTurn = await saveTurnTcs.Task;
        savedTurn.SessionId.Should().Be("sess_1");
        savedTurn.Question.Should().Be(request.Question);
        savedTurn.Intent.Should().Be("DirectedIntegration_DataRetrieval");
        savedTurn.Sql.Should().Be("SELECT TOP 10 TM.ContractID FROM ContractViewWithPaid TM");
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldStoreRawIntentInCache_NotDirectedIntegrationPrefix()
    {
        var sut = CreateSut(queryCacheEnabled: true);
        var request = CreateSampleRequest(244);
        var storedIntentTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(null));

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                Data = new List<dynamic> { new { TotalOrder = 100 } },
                RewrittenSql = "SELECT TOP 100 TotalOrder FROM ContractViewWithPaid",
                Intent = "PredictionWithDataRetrieval",
                PageId = 244
            }));

        A.CallTo(() => _predictionService.GeneratePredictionWithUsageAsync(
                request.Question, "sess_1", "default", 5, A<Guid?>._, A<CancellationToken>._, 244, A<IEnumerable<dynamic>?>._))
            .Returns(Task.FromResult(new PredictionGenerationResult("توقع", 10, 5, 0, 0.0001m)));

        A.CallTo(() => _queryCacheService.StoreCachedSqlAsync(
                A<Guid>._, A<string>._, A<string>._, 244, "default", 5, A<string>._, A<CancellationToken>._))
            .Invokes(call => storedIntentTcs.TrySetResult(call.GetArgument<string>(6)!))
            .Returns(Task.FromResult("cache-pred"));

        await sut.HandleDirectedPageQueryAsync(request);

        var completed = await Task.WhenAny(storedIntentTcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(storedIntentTcs.Task);
        (await storedIntentTcs.Task).Should().Be("PredictionWithDataRetrieval");
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldRunPredictionPass_WhenIntentIsPredictionWithDataRetrieval()
    {
        var sut = CreateSut();
        var request = CreateSampleRequest(244);
        var saveTurnDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handlerResult = new QueryExecutionResult
        {
            Intent = "PredictionWithDataRetrieval",
            RewrittenSql = "SELECT TOP 100 TotalOrder FROM ContractViewWithPaid",
            Data = new List<dynamic> { new { TotalOrder = 500 } },
            PageId = 244,
            InputTokens = 100,
            OutputTokens = 40,
            CachedTokens = 10,
            LlmCostUsd = 0.0010m
        };

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(A<string>._, A<string>._, A<int>._, A<int?>._, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(null));

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(handlerResult));

        A.CallTo(() => _predictionService.GeneratePredictionWithUsageAsync(
                request.Question,
                "sess_1",
                "default",
                5,
                A<Guid?>._,
                A<CancellationToken>._,
                244,
                handlerResult.Data))
            .Returns(Task.FromResult(new PredictionGenerationResult(
                "التوقع للشهر القادم هو زيادة بنسبة 10%",
                InputTokens: 50,
                OutputTokens: 20,
                CachedTokens: 5,
                CostUsd: 0.0005m)));

        A.CallTo(() => _contextService.SaveTurnAsync(
                A<string>._, A<string>._, A<string>._, A<string?>._, A<IEnumerable<dynamic>?>._, A<int?>._, A<CancellationToken>._, A<bool?>._))
            .Invokes(() => saveTurnDone.TrySetResult(true))
            .Returns(Task.CompletedTask);

        var result = await sut.HandleDirectedPageQueryAsync(request);

        result.PredictionMessage.Should().Be("التوقع للشهر القادم هو زيادة بنسبة 10%");
        result.QueryInsights.Should().NotBeNull();
        result.QueryInsights!.Reasoning.Should().Be("التوقع للشهر القادم هو زيادة بنسبة 10%");
        result.InputTokens.Should().Be(150);
        result.OutputTokens.Should().Be(60);
        result.CachedTokens.Should().Be(15);
        result.LlmCostUsd.Should().Be(0.0015m);

        A.CallTo(() => _predictionService.GeneratePredictionWithUsageAsync(
                request.Question, "sess_1", "default", 5, A<Guid?>._, A<CancellationToken>._, 244, handlerResult.Data))
            .MustHaveHappenedOnceExactly();

        var completed = await Task.WhenAny(saveTurnDone.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(saveTurnDone.Task);
        await Task.Delay(50);

        A.CallTo(() => _contextService.SaveTurnAsync(
                A<string>._, A<string>._, A<string>._, A<string?>._, A<IEnumerable<dynamic>?>._, A<int?>._, A<CancellationToken>._, A<bool?>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_ShouldThrowInteractionRequiredException_WhenClarificationRequired()
    {
        var sut = CreateSut();
        var request = CreateSampleRequest(244);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(A<string>._, A<string>._, A<int>._, A<int?>._, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(null));

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                ErrorMessage = "CLARIFICATION_REQUIRED: هل تقصد مبيعات العام الحالي؟",
                Intent = "DataRetrieval",
                ConfidenceScore = 0.4f,
                PageId = 244
            }));

        var act = async () => await sut.HandleDirectedPageQueryAsync(request);

        await act.Should().ThrowAsync<InteractionRequiredException>()
            .WithMessage("*هل تقصد مبيعات العام الحالي؟*");

        A.CallTo(() => _contextService.SaveTurnAsync(
                "sess_1",
                $"سؤال المستخدم: {request.Question} | سؤال التوضيح: هل تقصد مبيعات العام الحالي؟",
                "Clarification",
                A<string?>._,
                null,
                244,
                A<CancellationToken>._,
                A<bool?>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_WhenClarificationRequired_ShouldPersistAmbiguousQueryLogInBackground()
    {
        var persistedLogTcs = new TaskCompletionSource<QueryLog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queryLogRepo = A.Fake<IQueryLogRepository>();
        A.CallTo(() => queryLogRepo.AddAsync(A<QueryLog>._, A<CancellationToken>._))
            .Invokes(call => persistedLogTcs.TrySetResult(call.GetArgument<QueryLog>(0)!))
            .ReturnsLazily(call => Task.FromResult(call.GetArgument<QueryLog>(0)!));

        var scope = A.Fake<IServiceScope>();
        var serviceProvider = A.Fake<IServiceProvider>();
        A.CallTo(() => scope.ServiceProvider).Returns(serviceProvider);
        A.CallTo(() => serviceProvider.GetService(typeof(IQueryLogRepository))).Returns(queryLogRepo);

        var scopeFactory = A.Fake<IServiceScopeFactory>();
        A.CallTo(() => scopeFactory.CreateScope()).Returns(scope);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Caching:QueryCache:Enabled"] = "false"
            })
            .Build();

        var sut = new QueryOrchestrator(
            _unifiedHandler,
            _predictionService,
            _queryCacheService,
            _contextService,
            _usageTracker,
            _logger,
            config,
            scopeFactory);

        var request = CreateSampleRequest(244);

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                ErrorMessage = "CLARIFICATION_REQUIRED: هل تقصد فواتير الشهر الحالي؟",
                ConfidenceScore = 0.42f,
                Intent = "DataRetrieval",
                PageId = 244,
                SchemaContext = "ContractViewWithPaid",
                InputTokens = 320,
                OutputTokens = 45,
                LlmCostUsd = 0.0021m
            }));

        InteractionRequiredException? thrown = null;
        try
        {
            await sut.HandleDirectedPageQueryAsync(request);
        }
        catch (InteractionRequiredException ex)
        {
            thrown = ex;
        }

        thrown.Should().NotBeNull();
        thrown!.QueryLogId.Should().NotBe(Guid.Empty);

        var completed = await Task.WhenAny(persistedLogTcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(persistedLogTcs.Task);

        var savedLog = await persistedLogTcs.Task;
        savedLog.Id.Should().Be(thrown.QueryLogId);
        savedLog.RawQuestion.Should().Be(request.Question);
        savedLog.TenantId.Should().Be("default");
        savedLog.CompanyId.Should().Be(5);
        savedLog.PageId.Should().Be(244);
        savedLog.IsAmbiguous.Should().BeTrue();
        savedLog.WasSuccessful.Should().BeFalse();
        savedLog.ErrorMessage.Should().Be("هل تقصد فواتير الشهر الحالي؟");
        savedLog.ConfidenceScore.Should().BeApproximately(0.42f, 0.001f);
        savedLog.SchemaContext.Should().Be("ContractViewWithPaid");
        savedLog.InputTokens.Should().Be(320);
        savedLog.OutputTokens.Should().Be(45);
        savedLog.GeminiCost.Should().Be(0.0021m);
        savedLog.HandlerType.Should().Be("DirectedIntegration_DataRetrieval");
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_WhenComIdIsNull_ShouldPassZeroToCacheLookupAndStore()
    {
        var sut = CreateSut(queryCacheEnabled: true);
        var request = CreateSampleRequest(244);
        request.ComID = null;

        var storeDone = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 0, 244, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(null));

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                Data = new List<dynamic>(),
                RewrittenSql = "SELECT TOP 1000 TM.ContractID FROM ContractViewWithPaid TM",
                Intent = "DataRetrieval",
                PageId = 244
            }));

        A.CallTo(() => _queryCacheService.StoreCachedSqlAsync(
                A<Guid>._, A<string>._, A<string>._, 244, "default", 0, A<string>._, A<CancellationToken>._))
            .Invokes(call => storeDone.TrySetResult(call.GetArgument<int>(5)))
            .Returns(Task.FromResult(Guid.NewGuid().ToString()));

        await sut.HandleDirectedPageQueryAsync(request);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 0, 244, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        var completedTask = await Task.WhenAny(storeDone.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completedTask.Should().Be(storeDone.Task);
        (await storeDone.Task).Should().Be(0);
    }

    [Theory]
    [InlineData(true, "CLARIFICATION_REQUIRED: تعذر تنفيذ الاستعلام")]
    [InlineData(false, "CLARIFICATION_REQUIRED: الاستعلام يحتوي على أعمدة أو جداول غير موجودة في قاعدة البيانات")]
    public async Task HandleDirectedPageQueryAsync_WhenSanitizerExhaustionClarification_ShouldSkipSaveTurnAsync_AndStillThrowInteractionRequiredException(
        bool selfHealingUsed,
        string errorMessage)
    {
        var sut = CreateSut(queryCacheEnabled: false);
        var request = CreateSampleRequest(244);

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                ErrorMessage = errorMessage,
                SelfHealingUsed = selfHealingUsed,
                ConfidenceScore = 0.25f,
                Intent = "DataRetrieval",
                PageId = 244
            }));

        var act = async () => await sut.HandleDirectedPageQueryAsync(request);

        await act.Should().ThrowAsync<InteractionRequiredException>();

        A.CallTo(() => _contextService.SaveTurnAsync(
                A<string>._, A<string>._, A<string>._, A<string?>._, A<IEnumerable<dynamic>?>._, A<int?>._, A<CancellationToken>._, A<bool?>._))
            .MustNotHaveHappened();
    }

    [Theory]
    [InlineData("DataRetrieval", "DirectedIntegration_DataRetrieval")]
    [InlineData(null, "DirectedIntegration_Failed")]
    public async Task HandleDirectedPageQueryAsync_WhenNonClarificationFailure_ShouldPersistFailedQueryLogInBackground(
        string? handlerIntent,
        string expectedHandlerType)
    {
        var persistedLogTcs = new TaskCompletionSource<QueryLog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queryLogRepo = A.Fake<IQueryLogRepository>();
        A.CallTo(() => queryLogRepo.AddAsync(A<QueryLog>._, A<CancellationToken>._))
            .Invokes(call => persistedLogTcs.TrySetResult(call.GetArgument<QueryLog>(0)!))
            .ReturnsLazily(call => Task.FromResult(call.GetArgument<QueryLog>(0)!));

        var scope = A.Fake<IServiceScope>();
        var serviceProvider = A.Fake<IServiceProvider>();
        A.CallTo(() => scope.ServiceProvider).Returns(serviceProvider);
        A.CallTo(() => serviceProvider.GetService(typeof(IQueryLogRepository))).Returns(queryLogRepo);

        var scopeFactory = A.Fake<IServiceScopeFactory>();
        A.CallTo(() => scopeFactory.CreateScope()).Returns(scope);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Caching:QueryCache:Enabled"] = "false"
            })
            .Build();

        var sut = new QueryOrchestrator(
            _unifiedHandler,
            _predictionService,
            _queryCacheService,
            _contextService,
            _usageTracker,
            _logger,
            config,
            scopeFactory);

        var request = CreateSampleRequest(244);

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                ErrorMessage = "JSON parse failure after self-healing retry",
                RewrittenSql = "SELECT * FROM BrokenView",
                InputTokens = 510,
                OutputTokens = 85,
                LlmCostUsd = 0.0034m,
                SelfHealingUsed = true,
                SchemaContext = "ContractViewWithPaid",
                Intent = handlerIntent,
                PageId = 244
            }));

        var result = await sut.HandleDirectedPageQueryAsync(request);

        result.IsSuccess.Should().BeFalse();

        var completed = await Task.WhenAny(persistedLogTcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(persistedLogTcs.Task);

        var savedLog = await persistedLogTcs.Task;
        savedLog.RawQuestion.Should().Be(request.Question);
        savedLog.WasSuccessful.Should().BeFalse();
        savedLog.ErrorMessage.Should().Be("JSON parse failure after self-healing retry");
        savedLog.GeneratedSql.Should().Be("SELECT * FROM BrokenView");
        savedLog.InputTokens.Should().Be(510);
        savedLog.OutputTokens.Should().Be(85);
        savedLog.GeminiCost.Should().Be(0.0034m);
        savedLog.SelfHealingUsed.Should().BeTrue();
        savedLog.SchemaContext.Should().Be("ContractViewWithPaid");
        savedLog.HandlerType.Should().Be(expectedHandlerType);
        savedLog.TenantId.Should().Be("default");
        savedLog.CompanyId.Should().Be(5);
        savedLog.PageId.Should().Be(244);
    }

    [Fact]
    public async Task HandleDirectedPageQueryAsync_WhenRecentTurnIsClarification_ShouldSkipCacheLookupAndStore()
    {
        var sut = CreateSut(queryCacheEnabled: true);
        var request = CreateSampleRequest(244);
        request.Question = "فواتير مبيعات عام 2025 في فرع الرياض";
        var saveTurnDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        A.CallTo(() => _contextService.GetRecentContextAsync("sess_1", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult(new List<ConversationTurn>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SessionId = "sess_1",
                    Question = "سؤال المستخدم: هات الفواتير | سؤال التوضيح: لأي سنة وأي فرع؟",
                    Intent = "Clarification",
                    SqlExecuted = null,
                    PageId = 244
                }
            }));

        A.CallTo(() => _contextService.SaveTurnAsync(
                A<string>._, A<string>._, A<string>._, A<string?>._, A<IEnumerable<dynamic>?>._, A<int?>._, A<CancellationToken>._, A<bool?>._))
            .Invokes(() => saveTurnDone.TrySetResult(true))
            .Returns(Task.CompletedTask);

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                Data = new List<dynamic> { new { ContractID = 1 } },
                RewrittenSql = "SELECT TOP 1000 TM.ContractID FROM ContractViewWithPaid TM",
                Intent = "DataRetrieval",
                PageId = 244
            }));

        var result = await sut.HandleDirectedPageQueryAsync(request);

        result.IsCached.Should().BeFalse();

        var completed = await Task.WhenAny(saveTurnDone.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(saveTurnDone.Task);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(A<string>._, A<string>._, A<int>._, A<int?>._, A<CancellationToken>._))
            .MustNotHaveHappened();

        A.CallTo(() => _queryCacheService.StoreCachedSqlAsync(
                A<Guid>._, A<string>._, A<string>._, A<int>._, A<string>._, A<int>._, A<string>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Theory]
    [InlineData(true, "SELECT TOP 10 TM.ContractID FROM ContractViewWithPaid TM")]
    [InlineData(false, "SELECT * FROM (SELECT TOP 10 TM.ContractID, TM.TotalOrder FROM ContractViewWithPaid TM ORDER BY TM.CreatedAt DESC) AS prev ORDER BY prev.TotalOrder DESC")]
    public async Task HandleDirectedPageQueryAsync_WhenResultIsFollowUpOrUsesDerivedTableSubquery_ShouldSkipCacheStore(
        bool resultIsFollowUp,
        string rewrittenSql)
    {
        var sut = CreateSut(queryCacheEnabled: true);
        var request = CreateSampleRequest(244);
        request.Question = "اعرض العقود المطلوبة مرتبة تنازليا حسب الإجمالي";
        var saveTurnDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        A.CallTo(() => _queryCacheService.TryGetCachedSqlAsync(request.Question, "default", 5, 244, A<CancellationToken>._))
            .Returns(Task.FromResult<CachedQueryResult?>(null));

        A.CallTo(() => _unifiedHandler.HandleAsync(request.Question, A<IntentHandlerContext>._, A<CancellationToken>._))
            .Returns(Task.FromResult(new QueryExecutionResult
            {
                Data = new List<dynamic> { new { ContractID = 1 } },
                RewrittenSql = rewrittenSql,
                Intent = "DataRetrieval",
                PageId = 244,
                IsFollowUp = resultIsFollowUp
            }));

        A.CallTo(() => _contextService.SaveTurnAsync(
                A<string>._, A<string>._, A<string>._, A<string?>._, A<IEnumerable<dynamic>?>._, A<int?>._, A<CancellationToken>._, A<bool?>._))
            .Invokes(() => saveTurnDone.TrySetResult(true))
            .Returns(Task.CompletedTask);

        await sut.HandleDirectedPageQueryAsync(request);

        var completed = await Task.WhenAny(saveTurnDone.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        completed.Should().Be(saveTurnDone.Task);

        A.CallTo(() => _queryCacheService.StoreCachedSqlAsync(
                A<Guid>._, A<string>._, A<string>._, A<int>._, A<string>._, A<int>._, A<string>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }
}
