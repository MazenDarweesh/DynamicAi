using DynamicAi.Domain.Entities;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.RegularExpressions;

namespace DynamicAi.Application.Services.Handlers;

/// <summary>
/// Formats page-isolated conversation history into a compact prompt block.
/// </summary>
public static class ConversationHistoryFormatter
{
    public static string BuildConversationHistoryBlock(
        List<ConversationTurn>? conversationHistory,
        int currentPageId,
        ILogger? logger = null)
    {
        if (conversationHistory == null || !conversationHistory.Any()) return string.Empty;

        var allSqlTurns = conversationHistory.Where(t => !string.IsNullOrEmpty(t.SqlExecuted)).ToList();
        var samePageSqlTurnsCount = allSqlTurns.Count(t => (t.PageId ?? 0) == currentPageId);

        var chronologicalTurns = conversationHistory
            .Where(t => (t.PageId ?? 0) == currentPageId
                && (!string.IsNullOrEmpty(t.SqlExecuted)
                    || (t.IsRelevantForContext
                        && !string.IsNullOrWhiteSpace(t.Question)
                        && t.Intent?.Contains("Clarification", StringComparison.OrdinalIgnoreCase) == true)))
            .OrderBy(t => t.CreatedAt)
            .ToList();

        if (allSqlTurns.Count > samePageSqlTurnsCount)
        {
            logger?.LogWarning("🔪 [ConversationHistory] HISTORY SLICED: Removed {HiddenTurns} unrelated prior SQL queries from LLM context to prevent cross-page contamination (Current Context PageID: {CurrentPageId}).",
                allSqlTurns.Count - samePageSqlTurnsCount, currentPageId);
        }

        if (!chronologicalTurns.Any()) return string.Empty;

        int anchorIdx = -1;
        for (int i = chronologicalTurns.Count - 1; i >= 0; i--)
        {
            var t = chronologicalTurns[i];
            bool precedesClarification = i > 0 &&
                chronologicalTurns[i - 1].Intent?.Contains("Clarification", StringComparison.OrdinalIgnoreCase) == true;
            bool isStandaloneAnchor = !string.IsNullOrEmpty(t.SqlExecuted)
                && !t.IsFollowUp
                && !precedesClarification
                && (t.HasAuthoritativeFollowUp || !FollowUpQuestionDetector.IsLikelyFollowUp(t.Question))
                && !FollowUpQuestionDetector.HasDerivedTableSubquery(t.SqlExecuted)
                && !(i > 0 && FollowUpQuestionDetector.IsPureScalarCountSql(t.SqlExecuted));

            if (isStandaloneAnchor)
            {
                anchorIdx = i;
                break;
            }
        }

        var activeChain = anchorIdx > 0
            ? chronologicalTurns.Skip(anchorIdx).ToList()
            : chronologicalTurns;

        if (activeChain.Any(t => !string.IsNullOrEmpty(t.SqlExecuted) && !FollowUpQuestionDetector.IsPureScalarCountSql(t.SqlExecuted)))
        {
            activeChain = activeChain
                .Where(t => string.IsNullOrEmpty(t.SqlExecuted) || !FollowUpQuestionDetector.IsPureScalarCountSql(t.SqlExecuted))
                .ToList();
        }

        var relevantTurns = activeChain
            .OrderByDescending(t => t.CreatedAt)
            .Take(5)
            .ToList();

        if (!relevantTurns.Any()) return string.Empty;

        var historyBuilder = new StringBuilder();
        for (int i = 0; i < relevantTurns.Count; i++)
        {
            var turn = relevantTurns[i];
            if (!string.IsNullOrEmpty(turn.SqlExecuted))
            {
                historyBuilder.AppendLine($"[Turn {i + 1}] Q: \"{turn.Question}\"");
                historyBuilder.AppendLine($"         SQL: {CompressSqlForHistory(turn.SqlExecuted)}");
            }
            else if (turn.Intent?.Contains("Clarification", StringComparison.OrdinalIgnoreCase) == true)
            {
                historyBuilder.AppendLine($"[Turn {i + 1}] Clarification Asked: \"{turn.Question}\"");
            }
        }

        return historyBuilder.ToString().Trim();
    }

    public static string CompressSqlForHistory(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return sql;

        var result = Regex.Replace(sql, @"\bSELECT\s+TOP\s+1000\s+", "SELECT ", RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"\s+", " ").Trim();
        result = Regex.Replace(result,
            @"\s*AND\s*\(\s*\(\s*1\s*=\s*1.*?\)\s*\)\s*;?\s*$",
            ";", RegexOptions.Singleline | RegexOptions.IgnoreCase).Trim();

        if (!result.EndsWith(";")) result += ";";
        return result;
    }
}
