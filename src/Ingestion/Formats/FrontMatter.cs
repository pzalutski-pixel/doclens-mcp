namespace DocLensMcp.Ingestion;

/// <summary>
/// What a Markdown document's front matter states about it: its title, its status, its date as written, its other
/// fields that hold a scalar or a list, the line after the block, and where the block states the title, when what it
/// states there is the whole title. The block is found by its delimiters (the file's own first
/// line is <c>---</c> or <c>+++</c>, and the block closes with <c>---</c> or <c>...</c>, or
/// <c>+++</c>) and read by its format's own parser: it is front matter when YAML reads it as a
/// mapping, or TOML as a table, holding a key and a value, and content otherwise. A block longer than
/// <see cref="MaxChars"/>, nested deeper than <see cref="MaxDepth"/>, or that its parser fails on is
/// content with a warning. A repeated key keeps its first statement and is a warning, which says a
/// value was kept only when one was; a key too long to be a label is left out with a warning.
/// <c>title</c>, <c>status</c> and <c>date</c> match in any case. A block that could not be read is stated in
/// <see cref="Warnings"/>, never thrown.
/// </summary>
internal sealed record FrontMatter(int BodyLine, string? Title, string? Status, string? Date,
    IReadOnlyDictionary<string, string> Metadata, IReadOnlyList<string> Warnings, (int Start, int End)? TitleSpan = null)
{
    /// <summary>How many characters a delimiter line holds once the whitespace after it is gone.</summary>
    public const int DelimiterLength = 3;

    /// <summary>The most fields kept; a document is text doclens did not write, and an answer is bounded.</summary>
    public const int MaxFields = 50;

    /// <summary>The most lines named one by one in a warning of one kind; the rest are counted.</summary>
    public const int MaxNamedLines = 5;

    /// <summary>The most characters a block may hold and be read: a front matter is a few lines, and its parser is given no more.</summary>
    public const int MaxChars = 64 * 1024;

    /// <summary>The deepest a block may nest and be read, the block's own mapping or table counting as the first level.</summary>
    public const int MaxDepth = 64;

    /// <summary>
    /// Whether the raw text's own first line — before normalizing drops the
    /// blank lines above it — is a front matter delimiter.
    /// </summary>
    public static bool Opens(string raw)
    {
        var text = raw.AsSpan().TrimStart('\uFEFF');
        var end = text.IndexOfAny('\n', '\r');
        var first = end < 0 ? text : text[..end];
        return Delimiter(first, "---") || Delimiter(first, "+++");
    }

    /// <summary>
    /// The front matter the document's first lines hold, or null when the first line opens none or the
    /// block is no mapping with a key and a value. A block never closed is no block: the document is
    /// read as text from its first line. When the block begins with a key and a value, front matter
    /// somebody meant (<see cref="Begun"/>), a block never closed, longer than <see cref="MaxChars"/> or
    /// refused by its parser is a warning; a block that begins otherwise, such as a document opening
    /// with a thematic break, is content and says nothing.
    /// </summary>
    public static FrontMatter? Read(TextLines lines)
    {
        var yaml = Delimiter(lines.Span(0), "---");
        if (!yaml && !Delimiter(lines.Span(0), "+++"))
            return null;
        var close = -1;
        for (var i = 1; i < lines.Count && close < 0; i++)
        {
            if (yaml ? Delimiter(lines.Span(i), "---") || Delimiter(lines.Span(i), "...") : Delimiter(lines.Span(i), "+++"))
                close = i;
        }
        if (close < 0)
            return Begun(lines, yaml) ? AsText("front matter opened on line 1 is never closed; the document is read as text from its first line") : null;
        var block = close > 1 ? lines.Text[lines.Start(1)..lines.End(close - 1)] : "";
        if (block.Length > MaxChars)
            return Begun(lines, yaml) ? AsText($"front matter on lines 1 to {close + 1} is longer than {MaxChars} characters; it is read as text") : null;
        var entries = EntriesOf(block, yaml);
        if (entries.Unread is { } why)
            return AsText($"front matter on lines 1 to {close + 1} {why}; it is read as text");
        if (entries.RefusedAt is { } refused && Begun(lines, yaml))
            return AsText($"front matter on lines 1 to {close + 1} is no {(yaml ? "YAML" : "TOML")} its parser reads, from line {refused + 1}; it is read as text");
        return entries.IsMapping ? Kept(entries.Entries, close + 1, lines.Start(1)) : null;
    }

    /// <summary>
    /// Whether the line after the delimiter is a key and a value: one its
    /// format reads as a mapping or a table, or a bare key followed by
    /// <c>: </c> in YAML or <c>=</c> in TOML and a value, which is how a
    /// writer begins front matter even when the value is one the format refuses.
    /// </summary>
    private static bool Begun(TextLines lines, bool yaml)
    {
        if (lines.Count < 2 || lines.Span(1).Length > MaxChars)
            return false;
        var line = lines.Span(1);
        var at = yaml ? line.IndexOf(": ", StringComparison.Ordinal) : line.IndexOf('=');
        var key = at > 0 ? line[..at].Trim(" \t") : default;
        var bare = key.Length > 0 && (char.IsLetterOrDigit(key[0]) || key[0] == '_');
        return (bare && !line[(at + 1)..].Trim(" \t").IsEmpty) || EntriesOf(lines[1], yaml).IsMapping;
    }

    private static FrontMatterEntries EntriesOf(string block, bool yaml) =>
        yaml ? YamlFrontMatter.Read(block) : TomlFrontMatter.Read(block);

    /// <summary>A block read as the document's text from its first line, with the warning that says why.</summary>
    private static FrontMatter AsText(string warning) =>
        new(0, null, null, null, new Dictionary<string, string>(StringComparer.Ordinal), new[] { warning });

    /// <summary>
    /// What a block's entries, which start at <paramref name="start"/> of the text, keep: each key's first statement, the
    /// values an answer may quote, bounded.
    /// </summary>
    private static FrontMatter Kept(IReadOnlyList<FrontMatterEntry> entries, int bodyLine, int start)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var roles = new Dictionary<string, string>(StringComparer.Ordinal);
        var stated = new Dictionary<string, (int Line, bool Kept)>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var tooLong = 0;
        var restated = 0;
        var tooMany = false;
        (int, int)? titleSpan = null;
        foreach (var entry in entries)
        {
            // A block's line counts from the delimiter's, the file's first.
            var line = entry.Line + 1;
            var key = entry.Key;
            // A key is a label: one too long to be one is left out, never cut into a key another could share.
            if (key.Length > QuotedText.Max)
            {
                if (++tooLong <= MaxNamedLines)
                    warnings.Add($"front matter line {line} has a key longer than {QuotedText.Max} characters; it is left out");
                continue;
            }
            var role = Role(key);
            var name = role ?? key;
            if (stated.TryGetValue(name, out var first))
            {
                // Only a first statement that left a value keeps one; a map under a key keeps none.
                if (++restated <= MaxNamedLines)
                {
                    warnings.Add(first.Kept
                        ? $"front matter key '{key}' on line {line} was stated on line {first.Line}; the value on line {first.Line} is kept"
                        : $"front matter key '{key}' on line {line} was stated on line {first.Line}; line {line} is left out");
                }
                continue;
            }
            var kept = entry.Value != null && (role != null || fields.Count < MaxFields);
            stated[name] = (line, kept);
            if (entry.Value is not { } value)
                continue;
            if (role != null)
            {
                roles[role] = value;
                if (role == "title" && value.Length <= QuotedText.Max)
                    titleSpan = (start + entry.Start, start + entry.End);
            }
            else if (kept)
                fields[key] = QuotedText.Of(value);
            else
                tooMany = true;
        }
        if (tooLong > MaxNamedLines)
            warnings.Add($"{tooLong - MaxNamedLines} more lines of front matter have a key longer than {QuotedText.Max} characters; they are left out");
        if (restated > MaxNamedLines)
            warnings.Add($"{restated - MaxNamedLines} more front matter keys were stated again; each later statement is left out");
        if (tooMany)
            warnings.Add($"front matter holds more than {MaxFields} fields; the first {MaxFields} are kept");
        return new FrontMatter(bodyLine, Quoted(roles, "title"), Quoted(roles, "status"), Quoted(roles, "date"), fields, warnings, titleSpan);
    }

    /// <summary>What a key names whatever its case: the document's title, its status or its date; null for any other field.</summary>
    private static string? Role(string key) =>
        new[] { "title", "status", "date" }.FirstOrDefault(role => key.Equals(role, StringComparison.OrdinalIgnoreCase));

    private static string? Quoted(Dictionary<string, string> roles, string role) =>
        roles.TryGetValue(role, out var value) && value.Length > 0 ? QuotedText.Of(value) : null;

    /// <summary>A delimiter line: the three characters and nothing after them but spaces and tabs.</summary>
    private static bool Delimiter(ReadOnlySpan<char> line, string marker) =>
        line.StartsWith(marker, StringComparison.Ordinal) && line[marker.Length..].Trim(" \t").IsEmpty;
}
