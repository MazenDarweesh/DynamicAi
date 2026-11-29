using System.Text.RegularExpressions;

namespace DynamicAi.Application.Services.Handlers;

/// <summary>
/// Detects whether an incoming user question relies on prior conversation turns
/// rather than being a self-contained standalone query.
/// </summary>
public static partial class FollowUpQuestionDetector
{
    [GeneratedRegex(
        @"(?<!\p{L})(?:منهم|فيهم|منها|عليه|عليها|عليهم|ده|دي|دول|هؤلاء|نفسه|نفسها|نفسهم|السابق|السابقة|السابقين|قم\s+بذلك|بذلك|فقط|بس|كمان|أيضاً|ايضا|فين\s+التوقع|ليه|لماذا|them|those|these|previous|same|only|above|do\s+it|why)(?!\p{L})",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex FollowUpMarkerRegex();

    /// <summary>
    /// Returns <c>true</c> when <paramref name="question"/> is empty, very short (2 words or fewer),
    /// or contains Arabic/English context-dependent markers.
    /// </summary>
    public static bool IsLikelyFollowUp(string? question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return true;
        }

        var words = question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 2)
        {
            return true;
        }

        return FollowUpMarkerRegex().IsMatch(question);
    }
}
