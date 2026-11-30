using DocLensMcp.Ingestion;

namespace DocLensMcp.Application.Queries;

/// <summary>How a caller's heading text finds the pieces it names.</summary>
internal static class HeadingMatcher
{
    /// <summary>The pieces under the exact heading path first; else those under every path it is the trailing segment of (the last heading alone, or "Parent / Child").</summary>
    public static List<UnitRow> Match(IReadOnlyList<UnitRow> units, string heading)
    {
        var wanted = heading.Trim();
        var exact = units.Where(u => u.HeadingPath == wanted).ToList();
        if (exact.Count > 0)
            return exact;
        var suffix = Section.PathSeparator + wanted;
        return units.Where(u => u.HeadingPath.EndsWith(suffix, StringComparison.Ordinal)).ToList();
    }

    /// <summary>The Markdown heading line a section's path would be written as.</summary>
    public static string HeadingLine(string headingPath)
    {
        var segments = headingPath.Split(Section.PathSeparator);
        return new string('#', Math.Min(6, segments.Length)) + " " + segments[^1];
    }

    /// <summary>The headings a source does have, each once, for a not-found error's context.</summary>
    public static string[] HeadingsOf(IEnumerable<UnitRow> units) =>
        units.Where(u => u.HeadingPath.Length > 0).Select(u => u.HeadingPath).Distinct(StringComparer.Ordinal).ToArray();
}
