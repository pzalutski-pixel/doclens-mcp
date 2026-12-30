namespace DocLensMcp.Ingestion;

/// <summary>
/// What a document is once a format has read it, and the only shape the
/// pipeline ever sees: a title the document states about itself, its sections
/// in document order, its blocks (list items, code blocks, tables and front matter, each
/// where it lies in the text), which say where pieces are cut, the normalized text the
/// spans index into, and where each line of that text came from in the file. A
/// format produces one of these; nothing downstream knows whether it came from
/// Markdown, plain text or HTML.
/// </summary>
internal sealed record StructuredDocument(
    string? Title,
    IReadOnlyList<Section> Sections,
    string NormalizedText,
    // What the format could not read out of this document. A format never throws on content, so
    // this is how it says there was more it could not see: the pipeline stores these against the
    // source, and every answer over that corpus carries the reason.
    IReadOnlyList<string> Warnings)
{
    public StructuredDocument(string? title, IReadOnlyList<Section> sections, string normalizedText)
        : this(title, sections, normalizedText, Array.Empty<string>()) { }

    /// <summary>
    /// The status the document states about itself, a Markdown front matter's <c>status</c>, which its
    /// source row keeps; null when it states none.
    /// </summary>
    public string? Status { get; init; }

    /// <summary>The date the document states about itself, a front matter's <c>date</c>, as written; null when it states none.</summary>
    public string? Date { get; init; }

    /// <summary>
    /// The other fields the document states about itself, a front matter's keys that hold a scalar or a list of them; empty
    /// when it states none.
    /// </summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>How many lines the file has, as <see cref="Domain.FileLines"/> counts them.</summary>
    public int FileLines { get; init; }

    /// <summary>Where each line of <see cref="NormalizedText"/> came from in the file as written; null when the format does not say.</summary>
    public SourceLines? Lines { get; init; }

    /// <summary>
    /// The blocks of the text that are more than paragraphs, in document order, each before the ones nested in it; empty
    /// when it holds none or the format reads none.
    /// </summary>
    public IReadOnlyList<DocumentBlock> Blocks { get; init; } = Array.Empty<DocumentBlock>();
}

/// <summary>
/// One addressable part of a document: the heading path that names it and the
/// body under it, which the pipeline cuts into pieces. The heading's own line is
/// never part of <paramref name="Text"/>, so renaming a heading changes the
/// address and not the body. Text before the first heading, and the whole text
/// of a document with no headings, is one section with the empty path.
/// </summary>
internal sealed record Section(string HeadingPath, string Text, int CharStart, int CharEnd)
{
    /// <summary>What joins a nested heading to its parent in a heading path.</summary>
    public const string PathSeparator = " / ";

    /// <summary>Where the section's heading starts in the normalized text, or -1 for a section with no heading.</summary>
    public int HeadingStart { get; init; } = -1;

    /// <summary>
    /// The section's own heading as <see cref="HeadingLine"/> writes it, which says its level; empty for a section with no
    /// heading.
    /// </summary>
    public string Heading { get; init; } = "";

    /// <summary>A heading of <paramref name="level"/> as Markdown writes it on one line: <c>## Retries</c>.</summary>
    public static string HeadingLine(int level, string title) => $"{new string('#', level)} {title.Replace('\n', ' ')}".TrimEnd();

    /// <summary>
    /// The one section of a text with no headings: everything from <paramref name="from"/> to
    /// <paramref name="to"/>, blank lines at either end left out, or none when that is empty.
    /// </summary>
    public static List<Section> Whole(string text, int from, int to)
    {
        while (from < to && text[from] == '\n')
            from++;
        while (to > from && text[to - 1] == '\n')
            to--;
        return from < to ? new List<Section> { new("", text[from..to], from, to) } : new List<Section>();
    }

    /// <summary>
    /// The most characters a heading may have and still address a section. A heading path is an
    /// identifier an answer carries whole and a caller passes back to <c>get</c>, so a longer heading is
    /// read as text of the section above it, with a warning; otherwise a paragraph written as a heading
    /// would be in every address under it.
    /// </summary>
    public const int MaxHeadingChars = Identifiers.MaxLength;

    /// <summary>How many headings read as text a document's warnings name one by one; the rest are counted.</summary>
    public const int MaxNamedRefusals = 5;

    /// <summary>
    /// The most sections one document is read into; only a generated file holds this many. Past it
    /// the document is read no further, and its warnings say where the last section read ends.
    /// </summary>
    public const int MaxSections = 100_000;

    /// <summary>How many lines or blocks a format reads between checks of the call's token.</summary>
    public const int ReadsPerCheck = 4096;

    /// <summary>The warning of a document read to <see cref="MaxSections"/> sections and no further; <paramref name="where"/> says where the last one ends.</summary>
    public static string Capped(string where) =>
        $"the document holds more than {MaxSections} sections; it is read to the {MaxSections}th, which ends {where}, and no further";

    /// <summary>
    /// Whether a heading is too long to address a section; when it is, the
    /// first <see cref="MaxNamedRefusals"/> of a document are named in its
    /// warnings, and <paramref name="refused"/> counts every one.
    /// </summary>
    public static bool Refuses(string heading, string where, List<string> warnings, ref int refused)
    {
        if (heading.Length <= MaxHeadingChars)
            return false;
        if (++refused <= MaxNamedRefusals)
            warnings.Add($"{where} is {heading.Length} characters long; a heading may be at most {MaxHeadingChars}, so it is read as text");
        return true;
    }

    /// <summary>The warning that counts the headings read as text past the ones named, or null when every one was named.</summary>
    public static string? MoreRefused(int refused) =>
        refused <= MaxNamedRefusals
            ? null
            : $"{refused - MaxNamedRefusals} more headings are longer than {MaxHeadingChars} characters and are read as text";

    /// <summary>
    /// The heading path the open headings make, outermost first: at most
    /// <see cref="Identifiers.MaxHeadingDepth"/> of them, the deeper ones cut with a warning. No format
    /// this build reads nests past six; the bound holds for any format added later.
    /// </summary>
    public static string PathOf(IReadOnlyList<string> headings, List<string> warnings)
    {
        if (headings.Count <= Identifiers.MaxHeadingDepth)
            return string.Join(PathSeparator, headings);
        warnings.Add($"a heading path is {headings.Count} levels deep; it is cut at {Identifiers.MaxHeadingDepth}");
        return string.Join(PathSeparator, headings.Take(Identifiers.MaxHeadingDepth));
    }
}
