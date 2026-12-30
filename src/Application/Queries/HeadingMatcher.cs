using DocLensMcp.Ingestion;

namespace DocLensMcp.Application.Queries;

/// <summary>How a caller's heading text finds the sections it names.</summary>
internal static class HeadingMatcher
{
    /// <summary>
    /// The sections of the exact heading path first; else those of every path it is the trailing segment of (the last heading
    /// alone, or "Parent / Child").
    /// </summary>
    public static List<DocumentSection> Match(IReadOnlyList<DocumentSection> sections, string heading)
    {
        var wanted = heading.Trim();
        var exact = sections.Where(s => s.Path.Trim() == wanted).ToList();
        if (exact.Count > 0)
            return exact;
        var suffix = Section.PathSeparator + wanted;
        return sections.Where(s => s.Path.EndsWith(suffix, StringComparison.Ordinal)).ToList();
    }

    /// <summary>The heading paths of <paramref name="sections"/>, each once, without the empty one.</summary>
    public static string[] PathsOf(IEnumerable<DocumentSection> sections) =>
        sections.Select(s => s.Path).Where(path => path.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
}
