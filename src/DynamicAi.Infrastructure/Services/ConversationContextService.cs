using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using DynamicAi.Application.Interfaces;
using DynamicAi.Application.Services.Handlers;
using DynamicAi.Domain.Entities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration; // ✅ Added for GetValue<T>
using Microsoft.Extensions.Logging;

namespace DynamicAi.Infrastructure.Services;

public class ConversationContextService : IConversationContextService
{
    private const int MaxIrrelevantTurns = 2;
    private const int MaxSampleColumns = 8;
    private const int MaxSampleJsonChars = 2000;

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _sessionLocks =
        new(StringComparer.Ordinal);

    private readonly IMemoryCache _cache;
    private readonly ILogger<ConversationContextService> _logger;
    private readonly int _maxHistoryTurns;
    private readonly int _ttlMinutes;
    private readonly bool _enabled;

    public ConversationContextService(
        IMemoryCache cache,
        ILogger<ConversationContextService> logger,
        Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        _cache = cache;
        _logger = logger;

        // Load configuration with defensive fallbacks
        var section = configuration.GetSection("Caching:SessionMemory");
        _enabled = section.GetValue<bool>("Enabled", true);
        _ttlMinutes = section.GetValue<int>("TTLMinutes", 30);
        _maxHistoryTurns = section.GetValue<int>("MaxHistoryTurns", 8);

        _logger.LogDebug("SessionMemory Initialized: Enabled={Enabled}, TTL={TTL}m, MaxHistory={Max}",
            _enabled, _ttlMinutes, _maxHistoryTurns);
    }

    public async Task SaveTurnAsync(
        string sessionId,
        string question,
        string intent,
        string? sqlExecuted = null,
        dynamic? resultData = null,
        int? pageId = null,
        CancellationToken cancellationToken = default,
        bool? isFollowUp = null)
    {
        if (!_enabled) return;

        try
        {
            var cleanIntent = intent ?? string.Empty;

            string? sampleJson = null;

            // ✅ Bounded Statistical Sample logic
            if (resultData != null && !IsChatOnlyIntent(cleanIntent))
            {
                object? resultObj = (object?)resultData;
                _logger.LogDebug("ContextService: Processing resultData of type {Type}", resultObj?.GetType()?.Name ?? "Null");

                var resultsList = resultObj is System.Collections.IEnumerable rawEnumerable && resultObj is not string
                    ? rawEnumerable.Cast<object>().ToList()
                    : new List<object>();

                _logger.LogDebug("ContextService: Result list count: {Count}", resultsList.Count);

                if (resultsList.Count > 0)
                {
                    sampleJson = BuildBoundedSampleJson(resultsList);
                    _logger.LogDebug("ContextService: Sample JSON generated. Length: {Length}", sampleJson.Length);
                }
            }

            var turn = new ConversationTurn
            {
                Id = Guid.NewGuid(),
                SessionId = sessionId,
                Question = question,
                Intent = cleanIntent,
                SqlExecuted = sqlExecuted,
                ResultSampleJson = sampleJson,
                PageId = pageId,
                IsRelevantForContext = !IsChatOnlyIntent(cleanIntent),
                CreatedAt = DateTime.UtcNow
            };

            // ⚡ Thread-safe memory cache update
            var cacheKey = $"context-{sessionId}";
            var sessionLock = _sessionLocks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
            int totalTurns;
            bool deduplicated = false;

            await sessionLock.WaitAsync(cancellationToken);
            try
            {
                var existing = _cache.Get<List<ConversationTurn>>(cacheKey);
                var history = existing != null ? new List<ConversationTurn>(existing) : new List<ConversationTurn>();

                int lastSamePageIdx = history.FindLastIndex(
                    x => x.PageId == turn.PageId && x.IsRelevantForContext == turn.IsRelevantForContext);

                bool followsClarification = lastSamePageIdx >= 0 &&
                    history[lastSamePageIdx].Intent?.Contains("Clarification", StringComparison.OrdinalIgnoreCase) == true;
                turn.HasAuthoritativeFollowUp = isFollowUp.HasValue;
                turn.IsFollowUp = followsClarification ||
                    FollowUpQuestionDetector.HasDerivedTableSubquery(sqlExecuted) ||
                    (isFollowUp ?? FollowUpQuestionDetector.IsLikelyFollowUp(question));

                if (lastSamePageIdx >= 0 &&
                    string.Equals(NormalizeIntent(history[lastSamePageIdx].Intent), NormalizeIntent(turn.Intent), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(NormalizeForDedup(history[lastSamePageIdx].Question), NormalizeForDedup(turn.Question), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(NormalizeForDedup(history[lastSamePageIdx].SqlExecuted), NormalizeForDedup(turn.SqlExecuted), StringComparison.OrdinalIgnoreCase))
                {
                    var previous = history[lastSamePageIdx];
                    var updatedTurn = new ConversationTurn
                    {
                        Id = previous.Id,
                        SessionId = turn.SessionId,
                        Question = turn.Question,
                        Intent = turn.Intent,
                        SqlExecuted = turn.SqlExecuted,
                        ResultSampleJson = turn.ResultSampleJson ?? previous.ResultSampleJson,
                        PageId = turn.PageId,
                        IsRelevantForContext = turn.IsRelevantForContext,
                        IsFollowUp = turn.IsFollowUp,
                        HasAuthoritativeFollowUp = turn.HasAuthoritativeFollowUp,
                        CreatedAt = turn.CreatedAt
                    };
                    history.RemoveAt(lastSamePageIdx);
                    history.Add(updatedTurn);
                    deduplicated = true;
                }
                else
                {
                    history.Add(turn);
                }

                if (history.Count > _maxHistoryTurns)
                {
                    // Chat-only turns must never evict SQL/Clarification context turns.
                    var keepRelevant = history.Where(x => x.IsRelevantForContext)
                        .OrderByDescending(x => x.CreatedAt).Take(_maxHistoryTurns);
                    var keepChat = history.Where(x => !x.IsRelevantForContext)
                        .OrderByDescending(x => x.CreatedAt).Take(MaxIrrelevantTurns);
                    history = keepRelevant.Concat(keepChat).OrderBy(x => x.CreatedAt).ToList();
                }

                _cache.Set(cacheKey, history, CreateCacheEntryOptions(sessionId));
                totalTurns = history.Count;
            }
            finally
            {
                sessionLock.Release();
            }

            _logger.LogInformation(
                "Context saved for session {SessionId}: Intent={Intent}, HasSql={HasSql}, HasSample={HasSample}, TotalTurns={TotalTurns}, Deduplicated={Deduplicated}",
                sessionId.Length > 20 ? sessionId[..20] + "..." : sessionId,
                cleanIntent,
                !string.IsNullOrEmpty(sqlExecuted),
                !string.IsNullOrEmpty(sampleJson),
                totalTurns,
                deduplicated);
            _logger.LogDebug(
                "Context turn details for session {SessionId}: Question={Question}, SampleLength={SampleLength}",
                sessionId.Length > 20 ? sessionId[..20] + "..." : sessionId,
                question.Length > 80 ? question[..80] + "..." : question,
                sampleJson?.Length ?? 0);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save conversation turn to memory");
        }
    }

    public async Task<List<ConversationTurn>> GetRecentContextAsync(
        string sessionId,
        int limit = 5,
        int? pageId = null,
        CancellationToken cancellationToken = default)
    {
        if (!_enabled) return new List<ConversationTurn>();

        var cacheKey = $"context-{sessionId}";
        var sessionLock = _sessionLocks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        List<ConversationTurn>? relevant = null;

        await sessionLock.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue<List<ConversationTurn>>(cacheKey, out var history) && history != null)
            {
                relevant = history
                    .Where(x => x.IsRelevantForContext && (!pageId.HasValue || x.PageId == pageId.Value))
                    .OrderByDescending(x => x.CreatedAt)
                    .Take(limit)
                    .OrderBy(x => x.CreatedAt)
                    .ToList();
            }
        }
        finally
        {
            sessionLock.Release();
        }

        if (relevant != null)
        {
            if (relevant.Count > 0)
            {
                _logger.LogInformation(
                    "Context retrieved for session {SessionId}: {Count} turn(s) found",
                    sessionId,
                    relevant.Count);

                foreach (var turn in relevant)
                {
                    _logger.LogDebug(
                        "Context turn: Question={Question}, HasSql={HasSql}, SampleLength={SampleLength}",
                        turn.Question.Length > 60 ? turn.Question[..60] + "..." : turn.Question,
                        !string.IsNullOrEmpty(turn.SqlExecuted),
                        turn.ResultSampleJson?.Length ?? 0);
                }
            }
            else
            {
                _logger.LogInformation("No relevant context found for session {SessionId}", sessionId);
            }

            return relevant.ToList();
        }

        _logger.LogInformation("No context cache exists for session {SessionId}", sessionId);
        return new List<ConversationTurn>();
    }

    public async Task RemoveLastRelevantTurnAsync(string sessionId, int? pageId = null, CancellationToken cancellationToken = default)
    {
        if (!_enabled) return;

        var cacheKey = $"context-{sessionId}";
        var sessionLock = _sessionLocks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        ConversationTurn? removedTurn = null;

        await sessionLock.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue<List<ConversationTurn>>(cacheKey, out var existing) && existing != null && existing.Count > 0)
            {
                var history = new List<ConversationTurn>(existing);
                var lastRelevant = history
                    .Where(x => x.IsRelevantForContext && (!pageId.HasValue || x.PageId == pageId.Value))
                    .OrderByDescending(x => x.CreatedAt)
                    .FirstOrDefault();

                if (lastRelevant != null)
                {
                    history.Remove(lastRelevant);
                    _cache.Set(cacheKey, history, CreateCacheEntryOptions(sessionId));
                    removedTurn = lastRelevant;
                }
            }
        }
        finally
        {
            sessionLock.Release();
        }

        if (removedTurn != null)
        {
            _logger.LogInformation("[Context] 🗑️ Removed last relevant turn from session: {SessionId} (Question: {Question})", sessionId, removedTurn.Question);
        }
    }

    public async Task RemoveTurnByQuestionAsync(string sessionId, string question, int? pageId = null, CancellationToken cancellationToken = default)
    {
        if (!_enabled) return;

        var cacheKey = $"context-{sessionId}";
        var sessionLock = _sessionLocks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        bool cacheFound = false;
        ConversationTurn? removedTurn = null;

        await sessionLock.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue<List<ConversationTurn>>(cacheKey, out var existing) && existing != null && existing.Count > 0)
            {
                cacheFound = true;
                var history = new List<ConversationTurn>(existing);
                var cleanQuestion = question.Trim();

                // Try exact match first (case-insensitive)
                var turnToRemove = history
                    .Where(x => (!pageId.HasValue || x.PageId == pageId.Value) &&
                                x.Question.Trim().Equals(cleanQuestion, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x => x.CreatedAt)
                    .FirstOrDefault();

                // Fallback 1: Substring/contained match
                if (turnToRemove == null)
                {
                    turnToRemove = history
                        .Where(x => (!pageId.HasValue || x.PageId == pageId.Value) &&
                                    (x.Question.Contains(cleanQuestion, StringComparison.OrdinalIgnoreCase) ||
                                     cleanQuestion.Contains(x.Question, StringComparison.OrdinalIgnoreCase)))
                        .OrderByDescending(x => x.CreatedAt)
                        .FirstOrDefault();
                }

                // Fallback 2: Last relevant turn in the same page
                if (turnToRemove == null)
                {
                    turnToRemove = history
                        .Where(x => x.IsRelevantForContext && (!pageId.HasValue || x.PageId == pageId.Value))
                        .OrderByDescending(x => x.CreatedAt)
                        .FirstOrDefault();
                }

                if (turnToRemove != null)
                {
                    history.Remove(turnToRemove);
                    _cache.Set(cacheKey, history, CreateCacheEntryOptions(sessionId));
                    removedTurn = turnToRemove;
                }
            }
        }
        finally
        {
            sessionLock.Release();
        }

        if (removedTurn != null)
        {
            _logger.LogInformation("[Context] 🗑️ Removed turn from session: {SessionId} (Question: {Question})", sessionId, removedTurn.Question);
        }
        else if (cacheFound)
        {
            _logger.LogWarning("[Context] ⚠️ Could not find any turn matching question \"{Question}\" to remove in session: {SessionId}", question, sessionId);
        }
    }

    private static bool IsChatOnlyIntent(string? intent) =>
        string.Equals(NormalizeIntent(intent), "Chat", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeIntent(string? intent)
    {
        if (string.IsNullOrWhiteSpace(intent))
        {
            return string.Empty;
        }

        const string prefix = "DirectedIntegration_";
        var trimmed = intent.Trim();
        return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[prefix.Length..]
            : trimmed;
    }

    private static string NormalizeForDedup(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value.Trim(), @"\s+", " ");

    private MemoryCacheEntryOptions CreateCacheEntryOptions(string sessionId) =>
        new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(_ttlMinutes)
        }.RegisterPostEvictionCallback((_, _, reason, _) =>
        {
            if (reason != EvictionReason.Replaced)
            {
                _sessionLocks.TryRemove(sessionId, out _);
            }
        });

    private static string BuildBoundedSampleJson(IReadOnlyList<object> resultsList)
    {
        var columns = ExtractColumnNames(resultsList[0]);
        var sampleColumns = columns.Take(MaxSampleColumns).ToList();

        IEnumerable<object> selectedRows = resultsList.Count <= 6
            ? resultsList.Take(3)
            : resultsList.Take(2).Append(resultsList[^1]);

        var projectedRows = selectedRows
            .Select(row => ProjectSampleRow(row, sampleColumns))
            .ToList();

        var sample = new
        {
            rows = projectedRows,
            summary = new
            {
                total_rows = resultsList.Count,
                columns
            }
        };

        var sampleJson = JsonSerializer.Serialize(sample);
        if (sampleJson.Length > MaxSampleJsonChars)
        {
            sampleJson = JsonSerializer.Serialize(new
            {
                summary = new
                {
                    total_rows = resultsList.Count,
                    columns = columns.Take(15).ToList()
                }
            });
        }

        return sampleJson;
    }

    private static List<string> ExtractColumnNames(object? firstRow)
    {
        if (firstRow is IDictionary<string, object> dict)
        {
            return dict.Keys.ToList();
        }

        if (firstRow is null)
        {
            return new List<string>();
        }

        return firstRow.GetType()
            .GetProperties()
            .Select(p => p.Name)
            .ToList();
    }

    private static Dictionary<string, object?> ProjectSampleRow(object? row, IReadOnlyList<string> sampleColumns)
    {
        var projected = new Dictionary<string, object?>(sampleColumns.Count, StringComparer.OrdinalIgnoreCase);

        if (row is IDictionary<string, object> dict)
        {
            foreach (var col in sampleColumns)
            {
                if (dict.TryGetValue(col, out var value))
                {
                    projected[col] = value;
                }
            }

            return projected;
        }

        if (row is null)
        {
            return projected;
        }

        var rowType = row.GetType();
        foreach (var col in sampleColumns)
        {
            var prop = rowType.GetProperty(col);
            if (prop != null)
            {
                projected[col] = prop.GetValue(row);
            }
        }

        return projected;
    }
}
