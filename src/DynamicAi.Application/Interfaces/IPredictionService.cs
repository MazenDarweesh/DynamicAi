namespace DynamicAi.Application.Interfaces;

/// <summary>
/// Result of a prediction generation pass including token usage and USD cost.
/// </summary>
public sealed record PredictionGenerationResult(
    string? Text,
    int InputTokens,
    int OutputTokens,
    int CachedTokens,
    decimal CostUsd);

/// <summary>
/// Generates intelligent predictions/forecasts from conversation history and retrieved query results.
/// Replaces the legacy PredictIntentHandler.
/// </summary>
public interface IPredictionService
{
    Task<string?> GeneratePredictionAsync(
        string userQuestion,
        string sessionId,
        string? tenantId = null,
        int? companyId = null,
        Guid? queryLogId = null,
        CancellationToken cancellationToken = default,
        int? pageId = null,
        IEnumerable<dynamic>? currentData = null);

    async Task<PredictionGenerationResult> GeneratePredictionWithUsageAsync(
        string userQuestion,
        string sessionId,
        string? tenantId = null,
        int? companyId = null,
        Guid? queryLogId = null,
        CancellationToken cancellationToken = default,
        int? pageId = null,
        IEnumerable<dynamic>? currentData = null)
    {
        var text = await GeneratePredictionAsync(
            userQuestion,
            sessionId,
            tenantId,
            companyId,
            queryLogId,
            cancellationToken,
            pageId,
            currentData);

        return new PredictionGenerationResult(text, 0, 0, 0, 0m);
    }
}
