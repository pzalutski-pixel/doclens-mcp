namespace DocLensMcp.Application.Queries;

/// <summary>One section of a document as the index holds it: its pieces, in order, and what they say of it.</summary>
internal sealed record DocumentSection(IReadOnlyList<UnitRow> Pieces)
{
    /// <summary>The heading path that names it, empty for the text before the first heading.</summary>
    public string Path => Pieces[0].HeadingPath;

    /// <summary>Its own heading as Markdown writes it on one line, empty when it has none.</summary>
    public string Heading => Pieces[0].Heading;

    /// <summary>The lines of the file it occupies, from its heading on; null when they cannot be traced.</summary>
    public LineRange? Lines => Pieces[0].SectionLines;

    /// <summary>How many characters its own text has.</summary>
    public int Chars => Pieces.Sum(p => p.Joint.Length + p.Text.Length);

    /// <summary>Its heading's level, from 1 on; 0 when it has none.</summary>
    private int Level => Heading.Length - Heading.TrimStart('#').Length;

    /// <summary>The sections <paramref name="units"/>, a document's pieces in order, were cut from.</summary>
    public static List<DocumentSection> Of(IReadOnlyList<UnitRow> units) =>
        units.GroupBy(u => u.SectionOrdinal).Select(pieces => new DocumentSection(pieces.ToList())).ToList();

    /// <summary>
    /// This section and those under its heading: the ones after it in <paramref name="document"/> up to the next whose heading
    /// is of its level or above; this one alone when it has no heading.
    /// </summary>
    public List<DocumentSection> WithSubsections(IEnumerable<DocumentSection> document) =>
        document.SkipWhile(s => s != this).Skip(1).TakeWhile(s => Level > 0 && s.Level > Level).Prepend(this).ToList();
}
