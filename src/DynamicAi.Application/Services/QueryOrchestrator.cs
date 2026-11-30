using System.Diagnostics;
using DynamicAi.Application.Exceptions;
using DynamicAi.Application.Interfaces;
using DynamicAi.Application.Models;
using DynamicAi.Application.Models.DirectIntegration;
using DynamicAi.Application.Observability;
using DynamicAi.Application.Services.Handlers;
using DynamicAi.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DynamicAi.Application.Services;

/// <summary>
/// Orchestrates directed page query execution: isolated history, exact query cache lookup,
/// unified LLM handler execution, optional prediction pass, and background observability logging.
/// </summary>
public class QueryOrchestrator : IQueryOrchestrator
{
    private readonly IUnifiedQueryHandler _unifiedHandler;
    private readonly IPredictionService _predictionService;
    private readonly IQueryCacheService _queryCacheService;
    private readonly IConversationContextService _contextService;
    private readonly ILlmUsageTracker _usageTracker;
    private readonly ILogger<QueryOrchestrator> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly bool _queryCacheEnabled;

    public QueryOrchestrator(
        IUnifiedQueryHandler unifiedHandler,
        IPredictionService predictionService,
        IQueryCacheService queryCacheService,
        IConversationContextService contextService,
        ILlmUsageTracker usageTracker,
        ILogger<QueryOrchestrator> logger,
        IConfiguration configuration,
        IServiceScopeFactory scopeFactory)
    {
        _unifiedHandler = unifiedHandler;
        _predictionService = predictionService;
        _queryCacheService = queryCacheService;
        _contextService = contextService;
        _usageTracker = usageTracker;
        _logger = logger;
        _scopeFactory = scopeFactory;
        _queryCacheEnabled = !bool.TryParse(configuration["Caching:QueryCache:Enabled"], out var enabled) || enabled;
    }

    public async Task<QueryExecutionResult> HandleDirectedPageQueryAsync(
        DirectedPageAskRequest request,
        CancellationToken ct = default)
    {
        _logger.LogInformation("[Orchestrator] Directed Question: \"{Question}\" | Page: {PageName} (ID: {PageId})",
            request.Question, request.ExplicitContext.PageName, request.PageId);

        var startTimestamp = Stopwatch.GetTimestamp();
        var queryLogId = Guid.NewGuid();
        var sessionId = request.SessionId ?? "direct-integration";

        using var requestActivity = DynamicAiTelemetry.ActivitySource.StartActivity("query.orchestrate");
        requestActivity?.SetTag("page.id", request.PageId);
        requestActivity?.SetTag("tenant.id", request.TenantId);
        requestActivity?.SetTag("query.log_id", queryLogId.ToString());

        var recentTurns = await _contextService.GetRecentContextAsync(sessionId, 5, request.PageId, ct);
        bool hasActiveHistory = recentTurns.Count > 0;
        bool pendingClarification = hasActiveHistory && recentTurns[^1].Intent?.Contains("Clarification", StringComparison.OrdinalIgnoreCase) == true;
        bool isFollowUp = hasActiveHistory && (pendingClarification || FollowUpQuestionDetector.IsLikelyFollowUp(request.Question));

        CachedQueryResult? cachedResult = null;
        if (_queryCacheEnabled && !isFollowUp)
        {
            using var cacheActivity = DynamicAiTelemetry.ActivitySource.StartActivity("cache.lookup");
            cacheActivity?.SetTag("cache.mode", "exact_memory");
            cacheActivity?.SetTag("page.id", request.PageId);

            cachedResult = await _queryCacheService.TryGetCachedSqlAsync(
                request.Question,
                request.TenantId,
                request.ComID ?? 0,
                request.PageId,
                ct);

            bool cacheHit = cachedResult != null;
            cacheActivity?.SetTag("cache.hit", cacheHit);
            DynamicAiTelemetry.CacheRequests.Add(1,
                new KeyValuePair<string, object?>("cache.hit", cacheHit),
                new KeyValuePair<string, object?>("cache.mode", "exact_memory"));

            if (cachedResult != null)
            {
                _logger.LogInformation("[Orchestrator] Directed Cache HIT. CacheId: {CacheId}", cachedResult.CacheId);
            }
        }
        else if (_queryCacheEnabled && isFollowUp)
        {
            _logger.LogDebug("[Orchestrator] Exact cache lookup skipped for follow-up question with active history ({TurnCount} turns).", recentTurns.Count);
        }

        var context = new IntentHandlerContext
        {
            PreviousQuestion = request.PreviousQuestion,
            PreviousSql = request.PreviousSql,
            QueryLogId = queryLogId,
            TenantId = request.TenantId,
            CompanyId = request.ComID,
            SessionId = request.SessionId,
            ConversationHistory = recentTurns,
            ExplicitPageId = request.PageId,
            InjectedContext = request.ExplicitContext,
            CachedSql = cachedResult?.Sql,
            CachedPageId = cachedResult?.PageId,
            CachedIntent = cachedResult?.Intent,
            CachedCacheId = cachedResult?.CacheId,
            ConnectionString = request.ConnectionString
        };

        QueryExecutionResult? result = null;
        bool completedSuccessfully = false;

        try
        {
            result = await _unifiedHandler.HandleAsync(request.Question, context, ct);

            if (result.IsSuccess && result.Intent == "PredictionWithDataRetrieval")
            {
                await ExecutePredictionPassAsync(result, request, sessionId, queryLogId, ct);
            }

            if (!result.IsSuccess)
            {
                await HandleFailureResultAsync(result, request.Question, sessionId, queryLogId, ct);
            }

            var totalDurationMs = (int)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

            if (result.IsSuccess && !result.IsCached)
            {
                PersistSuccessInBackground(request, result, pendingClarification, sessionId, queryLogId, totalDurationMs);
            }
            else if (result.IsSuccess && result.IsCached)
            {
                PersistCacheHitInBackground(request, result, sessionId, queryLogId, totalDurationMs);
            }
            else
            {
                PersistQueryLogInBackground(queryLogId, "failure", "Background failure logging", new QueryLog
                {
                    Id = queryLogId,
                    RawQuestion = request.Question,
                    GeneratedSql = result.RewrittenSql,
                    WasSuccessful = false,
                    ErrorMessage = result.ErrorMessage,
                    SchemaContext = result.SchemaContext,
                    TenantId = request.TenantId,
                    CompanyId = request.ComID,
                    PageId = request.PageId,
                    CreatedAt = DateTime.UtcNow,
                    LatencyMs = totalDurationMs,
                    HandlerType = "DirectedIntegration_" + (!string.IsNullOrEmpty(result.Intent) ? result.Intent : "Failed"),
                    InputTokens = result.InputTokens,
                    OutputTokens = result.OutputTokens,
                    GeminiCost = result.LlmCostUsd,
                    ConfidenceScore = result.ConfidenceScore,
                    SelfHealingUsed = result.SelfHealingUsed
                });
            }

            if (string.IsNullOrEmpty(result.Intent) || result.Intent == "Unknown")
            {
                result.Intent = nameof(IntentType.DataRetrieval);
            }

            completedSuccessfully = result.IsSuccess;
            _logger.LogInformation("[Orchestrator] Directed Pipeline Completed in {Duration}ms", totalDurationMs);
            return result;
        }
        catch (InteractionRequiredException ex)
        {
            var latencyMs = (int)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            PersistClarificationInBackground(request, ex, result, queryLogId, latencyMs);
            throw;
        }
        catch (Exception ex)
        {
            var latencyMs = (int)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            requestActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            _logger.LogError(ex, "[Orchestrator] Pipeline Failed after {Duration}ms", latencyMs);
            PersistErrorInBackground(request, ex.Message, queryLogId, latencyMs, result?.Intent ?? "DirectedIntegration");
            throw;
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var intentTag = result?.Intent ?? "Unknown";
            var cachedTag = result?.IsCached ?? false;

            requestActivity?.SetTag("query.intent", intentTag);
            requestActivity?.SetTag("cache.hit", cachedTag);
            requestActivity?.SetTag("query.success", completedSuccessfully);

            DynamicAiTelemetry.RequestDurationMs.Record(elapsedMs,
                new KeyValuePair<string, object?>("intent", intentTag),
                new KeyValuePair<string, object?>("cache.hit", cachedTag),
                new KeyValuePair<string, object?>("success", completedSuccessfully));

            DynamicAiTelemetry.RequestsTotal.Add(1,
                new KeyValuePair<string, object?>("intent", intentTag),
                new KeyValuePair<string, object?>("cache.hit", cachedTag),
                new KeyValuePair<string, object?>("success", completedSuccessfully));
        }
    }

    private async Task ExecutePredictionPassAsync(
        QueryExecutionResult result,
        DirectedPageAskRequest request,
        string sessionId,
        Guid queryLogId,
        CancellationToken ct)
    {
        var prediction = await _predictionService.GeneratePredictionWithUsageAsync(
            request.Question,
            sessionId,
            request.TenantId,
            request.ComID,
            queryLogId,
            ct,
            pageId: request.PageId,
            currentData: result.Data);

        if (prediction == null)
        {
            return;
        }

        result.InputTokens += prediction.InputTokens;
        result.OutputTokens += prediction.OutputTokens;
        result.CachedTokens += prediction.CachedTokens;
        result.LlmCostUsd += prediction.CostUsd;

        if (!string.IsNullOrEmpty(prediction.Text))
        {
            result.PredictionMessage = prediction.Text;
            result.QueryInsights ??= new QueryInsightData { RetrievedContext = new List<string>() };
            result.QueryInsights.Reasoning = prediction.Text;
        }
    }

    private async Task HandleFailureResultAsync(
        QueryExecutionResult result,
        string requestQuestion,
        string sessionId,
        Guid queryLogId,
        CancellationToken ct)
    {
        _logger.LogWarning("[Orchestrator] Handler returned failure: {Error}", result.ErrorMessage);

        if (result.ErrorMessage?.StartsWith("CLARIFICATION_REQUIRED:") == true)
        {
            var clarification = result.ErrorMessage.Replace("CLARIFICATION_REQUIRED:", "").Trim();

            var isSanitizerExhaustion = result.SelfHealingUsed ||
                clarification.Contains("أعمدة أو جداول غير موجودة", StringComparison.Ordinal);

            if (!isSanitizerExhaustion)
            {
                await _contextService.SaveTurnAsync(
                    sessionId,
                    $"سؤال المستخدم: {requestQuestion} | سؤال التوضيح: {clarification}",
                    "Clarification",
                    result.RewrittenSql,
                    null,
                    result.PageId,
                    ct);
            }

            throw new InteractionRequiredException(clarification, queryLogId, result.ConfidenceScore ?? 0);
        }
    }

    private void PersistSuccessInBackground(
        DirectedPageAskRequest request,
        QueryExecutionResult result,
        bool pendingClarification,
        string sessionId,
        Guid queryLogId,
        int latencyMs)
    {
        var rawIntent = result.Intent ?? nameof(IntentType.DataRetrieval);
        var finalHandlerType = "DirectedIntegration_" + rawIntent;

        RunBackgroundPersistence(queryLogId, "success", "Background persistence", async services =>
        {
            var queryLogRepo = services.GetRequiredService<IQueryLogRepository>();
            var contextService = services.GetRequiredService<IConversationContextService>();
            var queryCacheService = services.GetRequiredService<IQueryCacheService>();
            var feedbackService = services.GetRequiredService<IFeedbackService>();

            await queryLogRepo.AddAsync(new QueryLog
            {
                Id = queryLogId,
                RawQuestion = request.Question,
                GeneratedSql = result.RewrittenSql,
                WasSuccessful = true,
                SchemaContext = result.SchemaContext,
                TenantId = request.TenantId,
                CompanyId = request.ComID,
                PageId = request.PageId,
                CreatedAt = DateTime.UtcNow,
                LatencyMs = latencyMs,
                HandlerType = finalHandlerType,
                InputTokens = result.InputTokens,
                OutputTokens = result.OutputTokens,
                GeminiCost = result.LlmCostUsd,
                ConfidenceScore = result.ConfidenceScore,
                SelfHealingUsed = result.SelfHealingUsed
            });

            await feedbackService.AutoCaptureExampleAsync(queryLogId, request.ComID);

            // The LLM's history_action is authoritative; the pre-LLM regex guess only gates cache lookup.
            bool effectiveIsFollowUp = pendingClarification || result.IsFollowUp || FollowUpQuestionDetector.HasDerivedTableSubquery(result.RewrittenSql);
            if (_queryCacheEnabled && !effectiveIsFollowUp && !string.IsNullOrWhiteSpace(result.RewrittenSql))
            {
                await queryCacheService.StoreCachedSqlAsync(
                    queryLogId,
                    request.Question,
                    result.RewrittenSql,
                    request.PageId,
                    request.TenantId,
                    request.ComID ?? 0,
                    rawIntent);
            }

            await contextService.SaveTurnAsync(
                sessionId,
                request.Question,
                finalHandlerType,
                result.RewrittenSql,
                result.Data,
                request.PageId,
                isFollowUp: effectiveIsFollowUp);
        });
    }

    private void PersistCacheHitInBackground(
        DirectedPageAskRequest request,
        QueryExecutionResult result,
        string sessionId,
        Guid queryLogId,
        int latencyMs)
    {
        RunBackgroundPersistence(queryLogId, "cache_hit", "Background Cache-HIT logging", async services =>
        {
            var queryLogRepo = services.GetRequiredService<IQueryLogRepository>();
            var contextService = services.GetRequiredService<IConversationContextService>();

            await queryLogRepo.AddAsync(new QueryLog
            {
                Id = queryLogId,
                RawQuestion = request.Question,
                GeneratedSql = result.RewrittenSql,
                WasSuccessful = true,
                SchemaContext = "Served from Directed Cache",
                TenantId = request.TenantId,
                CompanyId = request.ComID,
                PageId = request.PageId,
                CreatedAt = DateTime.UtcNow,
                LatencyMs = latencyMs,
                HandlerType = "DirectedCacheHit",
                InputTokens = result.InputTokens,
                OutputTokens = result.OutputTokens,
                GeminiCost = result.LlmCostUsd,
                ConfidenceScore = 1.0f
            });

            await contextService.SaveTurnAsync(
                sessionId,
                request.Question,
                "DirectedIntegration_" + (result.Intent ?? nameof(IntentType.DataRetrieval)),
                result.RewrittenSql,
                result.Data,
                request.PageId,
                isFollowUp: false);
        });
    }

    private void PersistClarificationInBackground(
        DirectedPageAskRequest request,
        InteractionRequiredException ex,
        QueryExecutionResult? result,
        Guid queryLogId,
        int latencyMs)
    {
        var intent = !string.IsNullOrEmpty(result?.Intent) && result.Intent != "Unknown"
            ? result.Intent
            : "ClarificationRequired";

        PersistQueryLogInBackground(queryLogId, "clarification", "Background clarification logging", new QueryLog
        {
            Id = queryLogId,
            RawQuestion = request.Question,
            GeneratedSql = result?.RewrittenSql,
            WasSuccessful = false,
            ErrorMessage = ex.ClarificationMessage,
            SchemaContext = result?.SchemaContext,
            TenantId = request.TenantId,
            CompanyId = request.ComID,
            PageId = request.PageId,
            CreatedAt = DateTime.UtcNow,
            LatencyMs = latencyMs,
            HandlerType = $"DirectedIntegration_{intent}",
            InputTokens = result?.InputTokens,
            OutputTokens = result?.OutputTokens,
            GeminiCost = result?.LlmCostUsd,
            ConfidenceScore = ex.ConfidenceScore,
            IsAmbiguous = true,
            SelfHealingUsed = result?.SelfHealingUsed ?? false
        });
    }

    private void PersistErrorInBackground(
        DirectedPageAskRequest request,
        string errorMessage,
        Guid queryLogId,
        int latencyMs,
        string handlerType)
    {
        PersistQueryLogInBackground(queryLogId, "error", "Background error logging", new QueryLog
        {
            Id = queryLogId,
            RawQuestion = request.Question,
            WasSuccessful = false,
            ErrorMessage = errorMessage,
            TenantId = request.TenantId,
            CompanyId = request.ComID,
            PageId = request.PageId,
            CreatedAt = DateTime.UtcNow,
            LatencyMs = latencyMs,
            HandlerType = handlerType
        });
    }

    private void PersistQueryLogInBackground(Guid queryLogId, string outcome, string failureContext, QueryLog entry)
    {
        RunBackgroundPersistence(queryLogId, outcome, failureContext, async services =>
        {
            var queryLogRepo = services.GetRequiredService<IQueryLogRepository>();
            await queryLogRepo.AddAsync(entry);
        });
    }

    private void RunBackgroundPersistence(
        Guid queryLogId,
        string outcome,
        string failureContext,
        Func<IServiceProvider, Task> persistAsync)
    {
        var parentCtx = Activity.Current?.Context ?? default;

        _ = Task.Run(async () =>
        {
            Activity.Current = null;
            using var bgActivity = DynamicAiTelemetry.ActivitySource.StartActivity(
                "bg.persist_telemetry",
                ActivityKind.Internal,
                parentContext: default,
                links: parentCtx != default ? new[] { new ActivityLink(parentCtx) } : null);
            bgActivity?.SetTag("query.log_id", queryLogId.ToString());
            bgActivity?.SetTag("bg.outcome", outcome);

            try
            {
                using var scope = _scopeFactory.CreateScope();
                await persistAsync(scope.ServiceProvider);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Orchestrator] {FailureContext} failed for QueryLog {LogId}", failureContext, queryLogId);
            }
        });
    }
}
