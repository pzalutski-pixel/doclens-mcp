namespace DocLensMcp.Ingestion;

/// <summary>
/// One key a front matter block states at its top level: its name as the format spells it; its value, which is
/// the scalar it holds or, when it holds a list of scalars, those (<see cref="ListOf"/>), and null when it holds any
/// other structure, an alias or nothing; the line of the block it is stated on, counting from 1; and where in the block the key starts and
/// its value ends.
/// </summary>
internal sealed record FrontMatterEntry(string Key, string? Value, int Line, int Start, int End)
{
    /// <summary>The value of a key that holds a list of scalars: those, in order, as one text, or null when there are none.</summary>
    public static string? ListOf(IReadOnlyCollection<string> items) => items.Count == 0 ? null : string.Join(", ", items);
}

/// <summary>
/// What a front matter block's format made of it: whether it is a mapping or
/// table holding a key and a value, the keys at its top level in the order
/// they are stated, and, for a block its parser did not read, why — it nests
/// deeper than <see cref="FrontMatter.MaxDepth"/>, or the parser failed on it
/// with something other than the syntax error it reports for text that is no
/// YAML or TOML — which leaves it unread and is said. A block the parser
/// refused with that syntax error names the line of the block, counting from
/// 1, where it did.
/// </summary>
internal sealed record FrontMatterEntries(IReadOnlyList<FrontMatterEntry> Entries, bool IsMapping, string? Unread, int? RefusedAt = null)
{
    /// <summary>A block that is no mapping or table, or holds no key and value: content.</summary>
    public static readonly FrontMatterEntries None = new(Array.Empty<FrontMatterEntry>(), false, null);

    /// <summary>A block nested deeper than a front matter is read.</summary>
    public static readonly FrontMatterEntries Deep =
        new(Array.Empty<FrontMatterEntry>(), false, $"nests deeper than {FrontMatter.MaxDepth} levels");

    /// <summary>A block that is no YAML or TOML, refused by its parser on line <paramref name="line"/> of the block, its first if the parser names none.</summary>
    public static FrontMatterEntries Refused(int line) => new(Array.Empty<FrontMatterEntry>(), false, null, Math.Max(1, line));

    /// <summary>A block its parser failed on: the parser's own fault, named by the exception it threw.</summary>
    public static FrontMatterEntries Failed(Exception thrown) =>
        new(Array.Empty<FrontMatterEntry>(), false, $"could not be read by its parser, which failed with {thrown.GetType().Name}");
}
