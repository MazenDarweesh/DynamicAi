using System.Text.RegularExpressions;

namespace DynamicAi.Application.Services.Handlers;

/// <summary>
/// Detects whether an incoming user question relies on prior conversation turns
/// rather than being a self-contained standalone query.
/// </summary>
public static partial class FollowUpQuestionDetector
{
    [GeneratedRegex(@"^\s*\d+[\.\)\-:]\s*", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LeadingNumberPrefixRegex();

    [GeneratedRegex(
        @"(?<!\p{L})(?:(?<!(?:اشترينا|اشتريت|بعنا|بعت|تعاملنا|اتعاملنا|طلبنا|استلمنا|صرفنا)\s+)(?:منهم|منها)|فيهم|عليه|عليها|عليهم|(?<!(?:الشهر|العام|السنة|الأسبوع|الاسبوع|اليوم|الربع|النصف)\s+)(?:ده|دي)|دول|هؤلاء|نفسه|نفسها|نفسهم|(?<!(?:الشهر|العام|السنة|الأسبوع|الاسبوع|اليوم|الربع|النصف)\s+(?:قبل\s+)?)(?:السابق|السابقة|السابقين)|قم\s+بذلك|بذلك|فقط|بس|كمان|أيضاً|ايضا|فين\s+التوقع|ليه|لماذا|رتبهم|رتبها|فلترهم|فلترها|صفيهم|جمعهم|احسبهم|اجمعهم|اعرضهم|هاتهم|جيبهم|عددهم|عددها|إجماليهم|اجماليهم|مجموعهم|أكبرهم|اكبرهم|أصغرهم|اصغرهم|فين|طب|طيب|وبالنسبة|بالنسبة|خليها|خليهم|اعملها|اعملهم|them|those|these|previous|same|only|above|do\s+it|why)(?!\p{L})",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex FollowUpMarkerRegex();

    [GeneratedRegex(@"\bFROM\s*\(\s*SELECT\b", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DerivedTableRegex();

    [GeneratedRegex(@"^\s*SELECT\s+(?:TOP\s+\d+\s+)?COUNT\s*\([^)]*\)\s*(?:AS\s+(?:\[[^\]]+\]|\S+)\s*)?FROM\b", RegexOptions.IgnoreCase | RegexOptions.Singleline, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PureScalarCountSqlRegex();

    [GeneratedRegex(@"\bGROUP\s+BY\b", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex GroupByRegex();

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

        var normalized = LeadingNumberPrefixRegex().Replace(question, string.Empty);
        var words = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 2)
        {
            return true;
        }

        return FollowUpMarkerRegex().IsMatch(normalized);
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="sql"/> wraps a prior query inside a derived table (<c>FROM (SELECT ...)</c>).
    /// </summary>
    public static bool HasDerivedTableSubquery(string? sql) =>
        !string.IsNullOrWhiteSpace(sql) && DerivedTableRegex().IsMatch(sql);

    /// <summary>
    /// Returns <c>true</c> when <paramref name="sql"/> is a pure scalar <c>COUNT(...)</c> query without <c>GROUP BY</c>.
    /// </summary>
    public static bool IsPureScalarCountSql(string? sql) =>
        !string.IsNullOrWhiteSpace(sql) &&
        PureScalarCountSqlRegex().IsMatch(sql) &&
        !GroupByRegex().IsMatch(sql);
}
