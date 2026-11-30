using DynamicAi.Domain.Entities;

namespace DynamicAi.Application.Interfaces;

public interface IConversationContextService
{
    Task SaveTurnAsync(
        string sessionId,
        string question,
        string intent,
        string? sqlExecuted = null,
        dynamic? resultData = null,
        int? pageId = null,
        CancellationToken cancellationToken = default,
        bool? isFollowUp = null);

    Task<List<ConversationTurn>> GetRecentContextAsync(
        string sessionId,
        int limit = 5,
        int? pageId = null,
        CancellationToken cancellationToken = default);

    Task RemoveLastRelevantTurnAsync(string sessionId, int? pageId = null, CancellationToken cancellationToken = default);

    Task RemoveTurnByQuestionAsync(string sessionId, string question, int? pageId = null, CancellationToken cancellationToken = default);
}
