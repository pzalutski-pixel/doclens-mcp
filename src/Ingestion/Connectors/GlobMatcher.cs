namespace DocLensMcp.Ingestion;

/// <summary>
/// The glob syntax of <c>DOCLENS_INCLUDE</c> and <c>DOCLENS_EXCLUDE</c>, matched against a source id:
/// forward slashes, <c>**</c> for any run of path segments including none, <c>*</c> for anything inside
/// one segment, <c>?</c> for one character. Names match without case on Windows and with case elsewhere,
/// except the last segment's extension, which matches without case on every platform so one folder holds
/// the same documents on Windows and Linux. Matching is segment-wise with a single backtrack point (the
/// classic wildcard algorithm), so several <c>**</c> against a deep path cost the path's length times the
/// pattern's, never a search over every way to split it.
/// </summary>
internal static class GlobMatcher
{
    private static readonly StringComparison _comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>Whether any of the patterns matches; an empty pattern list matches nothing.</summary>
    public static bool MatchesAny(IReadOnlyList<string> patterns, string path)
    {
        foreach (var pattern in patterns)
        {
            if (Matches(pattern, path))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Whether one of the patterns matches everything under <paramref name="folder"/>, whatever its name and depth: it ends
    /// in <c>**</c>, and what comes before that matches down to the folder. An entry with an empty name stands for all of
    /// them, since only stars match it.
    /// </summary>
    public static bool MatchesAllUnder(IReadOnlyList<string> patterns, string folder)
    {
        foreach (var pattern in patterns)
        {
            if ((pattern == "**" || pattern.EndsWith("/**", StringComparison.Ordinal)) && Matches(pattern, folder + "/"))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The patterns as one text, the same for every spelling of one set of them: each once, in a fixed order, and without case
    /// where they match without it. No pattern holds the comma they are joined by, which separates them in a setting.
    /// </summary>
    public static string SetOf(IReadOnlyList<string> patterns) =>
        string.Join(',', patterns.Select(Folded).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    private static string Folded(string pattern)
    {
        var segments = pattern.Split('/');
        FoldExtension(segments);
        var folded = string.Join('/', segments);
        return _comparison == StringComparison.OrdinalIgnoreCase ? folded.ToUpperInvariant() : folded;
    }

    public static bool Matches(string pattern, string path)
    {
        var patternSegments = pattern.Split('/');
        var pathSegments = path.Split('/');
        // The one case-insensitive part: an extension is folded on both sides
        // before the comparison, so the platform's own rule decides everything
        // else and `**/*.md` still claims `NOTES.MD` on Linux.
        FoldExtension(patternSegments);
        FoldExtension(pathSegments);
        return MatchSegments(patternSegments, pathSegments, _comparison == StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Lower-cases whatever follows the last dot of the last segment, in place.</summary>
    private static void FoldExtension(string[] segments)
    {
        var last = segments.Length - 1;
        if (last < 0)
            return;
        var dot = segments[last].LastIndexOf('.');
        if (dot < 0)
            return;
        segments[last] = segments[last][..dot] + segments[last][dot..].ToLowerInvariant();
    }

    /// <summary>
    /// Segments against segments. <c>**</c> is a star over whole segments and is
    /// matched the way a star always is: take it to match nothing, and on a
    /// later mismatch give it one more segment. Only the most recent <c>**</c>
    /// is ever reconsidered, which is what keeps the cost linear in the path.
    /// </summary>
    private static bool MatchSegments(string[] pattern, string[] path, bool ignoreCase)
    {
        int p = 0, s = 0, star = -1, mark = 0;
        while (s < path.Length)
        {
            if (p < pattern.Length && pattern[p] == "**")
            { star = p++; mark = s; continue; }
            if (p < pattern.Length && MatchSegment(pattern[p], path[s], ignoreCase))
            { p++; s++; continue; }
            if (star < 0)
                return false;
            p = star + 1;
            s = ++mark;
        }
        while (p < pattern.Length && pattern[p] == "**")
            p++;
        return p == pattern.Length;
    }

    /// <summary>One segment against one segment, with <c>*</c> and <c>?</c> and no backtracking blow-up.</summary>
    private static bool MatchSegment(string pattern, string segment, bool ignoreCase)
    {
        int p = 0, s = 0, star = -1, mark = 0;
        while (s < segment.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || Same(pattern[p], segment[s], ignoreCase)))
            { p++; s++; continue; }
            if (p < pattern.Length && pattern[p] == '*')
            { star = p++; mark = s; continue; }
            if (star < 0)
                return false;
            p = star + 1;
            s = ++mark;
        }
        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }

    private static bool Same(char a, char b, bool ignoreCase) =>
        a == b || (ignoreCase && char.ToUpperInvariant(a) == char.ToUpperInvariant(b));
}
