namespace DocLensMcp.Ingestion;

/// <summary>What a <see cref="DocumentBlock"/> is, which decides how it is cut when it is too large for one piece.</summary>
internal enum BlockKind
{
    /// <summary>An item of a list, from its marker on, or a term of a definition list with what defines it.</summary>
    Item,

    /// <summary>A code block, its fences included.</summary>
    Code,

    /// <summary>A table, whose rows are the <see cref="Row"/> blocks in it.</summary>
    Table,

    /// <summary>One row of a table.</summary>
    Row,

    /// <summary>The front matter a document opens with, its delimiters included.</summary>
    FrontMatter
}

/// <summary>
/// One block of a document that is more than a paragraph, at the span of the normalized text it occupies. A format lists
/// a document's blocks in document order, each before the ones nested in it; the text that lies in no block is paragraphs,
/// the runs between its blank lines.
/// </summary>
internal sealed record DocumentBlock(BlockKind Kind, int Start, int End)
{
    /// <summary>An item's number in a numbered list; null in a bulleted one and for every other block.</summary>
    public int? Number { get; init; }

    /// <summary>
    /// The text of a table's header rows, as <see cref="HeaderOf"/> gives it, which says what its columns are; null when the
    /// table has none and for every other block.
    /// </summary>
    public string? Header { get; init; }

    /// <summary>
    /// Where a front matter states the document's title, its key with it; null when the title is not from there or not the
    /// whole of what is stated, and for every other block.
    /// </summary>
    public (int Start, int End)? Title { get; init; }

    /// <summary>
    /// The header <paramref name="rows"/> make: each on a line of its own, every run of whitespace in it, as the padding of
    /// a table drawn in columns, one space. A row that holds nothing but bars names no column, and a header of none is null.
    /// </summary>
    public static string? HeaderOf(IEnumerable<string> rows)
    {
        var named = rows.Select(row => string.Join(' ', row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(row => row.AsSpan().ContainsAnyExcept('|', ' ')).ToList();
        return named.Count == 0 ? null : string.Join('\n', named);
    }
}
