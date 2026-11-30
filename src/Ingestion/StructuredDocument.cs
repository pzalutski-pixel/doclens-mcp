namespace DocLensMcp.Ingestion;

/// <summary>
/// What a document is once a format has read it, and the only shape the
/// pipeline ever sees: a title the document states about itself, its sections
/// in document order, the code blocks it holds (each Markdown fence and HTML
/// <c>pre</c>, with its language and where it lies; the pipeline stores none of
/// them, since a section's text carries each block as written, but never cuts a
/// piece inside one it need not), its list items (where pieces are cut, as at
/// paragraphs), the normalized text the spans index into, and
/// where each line of that text came from in the file. A format produces one of
/// these; nothing downstream knows whether it came from Markdown, plain text or HTML.
/// </summary>
internal sealed record StructuredDocument(
    string? Title,
    IReadOnlyList<Section> Sections,
    IReadOnlyList<CodeBlock> CodeBlocks,
    string NormalizedText,
    // What the format could not read out of this document. A format never throws on content, so
    // this is how it says there was more it could not see: the pipeline stores these against the
    // source, and every answer over that corpus carries the reason.
    IReadOnlyList<string> Warnings)
{
    public StructuredDocument(string? title, IReadOnlyList<Section> sections,
        IReadOnlyList<CodeBlock> codeBlocks, string normalizedText)
        : this(title, sections, codeBlocks, normalizedText, Array.Empty<string>()) { }

    /// <summary>
    /// The status the document states about itself, a Markdown front matter's <c>status</c>, which its
    /// source row keeps; null when it states none.
    /// </summary>
    public string? Status { get; init; }

    /// <summary>The other fields the document states about itself, a front matter's scalar keys; empty when it states none.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Where each line of <see cref="NormalizedText"/> came from in the file as written; null when the format does not say.</summary>
    public SourceLines? Lines { get; init; }

    /// <summary>
    /// The items of the lists the document holds (Markdown's numbered and bulleted items, HTML's <c>li</c>), in document
    /// order, an item before the items nested in it; empty when it holds none or the format has no lists.
    /// </summary>
    public IReadOnlyList<ListItem> ListItems { get; init; } = Array.Empty<ListItem>();
}

/// <summary>
/// One item of a list: the span of the normalized text it occupies, from its marker (from the start of the marker's line
/// when more than indentation comes before the marker there) to the end of its last line, how deep it is nested (0 for
/// an item in no other item) and its number in a numbered list, or null in a bulleted one.
/// </summary>
internal sealed record ListItem(int CharStart, int CharEnd, int Depth, int? Number);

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

/// <summary>
/// One code block, with the language tag the author wrote and the section it
/// sits in. <paramref name="Content"/> is the block's content as its format
/// reads it — a Markdown fence in a list item or a block quote has its
/// container's markers and indentation taken off — and
/// <paramref name="CharStart"/> to <paramref name="CharEnd"/> are the lines of
/// the text it was read from, starting on the line after the opening fence.
/// <paramref name="Closed"/> is false for a fence the document opens
/// and never closes: the text after it is not a block the author finished.
/// A format that has no such notion leaves it true.
/// </summary>
internal sealed record CodeBlock(
    string Language,
    string Content,
    string HeadingPath,
    int CharStart,
    int CharEnd,
    bool Closed = true);
