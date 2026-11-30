namespace DocLensMcp.Ingestion;

/// <summary>
/// The finer cuts of a paragraph too large for one piece. Its sentences, each ending at a full stop,
/// question or exclamation mark (and any closing quotes or brackets after it) followed by whitespace, or
/// at a CJK full stop, question or exclamation mark; a number that opens a line, as in an ordered list
/// item, ends none. A code block in the paragraph stands on its own between the sentences around it, and
/// its own cuts are its lines.
/// </summary>
internal static class SentenceBreaks
{
    /// <summary>What may close a sentence after its mark: quotes and brackets.</summary>
    private const string Closers = "\"')]”’»";

    /// <summary>The sentences and code blocks from <paramref name="start"/> to <paramref name="end"/>, in order, each trimmed of whitespace.</summary>
    public static List<(int Start, int End)> Sentences(string text, int start, int end, CodeRegions code)
    {
        var atoms = new List<(int Start, int End)>();
        var at = start;
        foreach (var (blockStart, blockEnd) in code.Within(start, end))
        {
            Prose(text, at, blockStart, atoms);
            atoms.Add((blockStart, blockEnd));
            at = blockEnd;
        }
        Prose(text, at, end, atoms);
        return atoms;
    }

    /// <summary>The lines of a code block from <paramref name="start"/> to <paramref name="end"/> that hold anything, each with its indentation.</summary>
    public static List<(int Start, int End)> Lines(string text, int start, int end)
    {
        var lines = new List<(int Start, int End)>();
        for (var at = start; at < end;)
        {
            var feed = text.IndexOf('\n', at, end - at);
            var stop = feed < 0 ? end : feed;
            if (stop > at)
                lines.Add((at, stop));
            at = stop + 1;
        }
        return lines;
    }

    private static void Prose(string text, int start, int end, List<(int Start, int End)> atoms)
    {
        var from = Skip(text, start, end);
        for (var i = from; i < end; i++)
        {
            var after = SentenceEnd(text, i, end);
            if (after < 0)
                continue;
            atoms.Add((from, after));
            from = Skip(text, after, end);
            i = from - 1;
        }
        var to = end;
        while (to > from && char.IsWhiteSpace(text[to - 1]))
            to--;
        if (to > from)
            atoms.Add((from, to));
    }

    /// <summary>Where the sentence whose mark is at <paramref name="i"/> ends, before the text's end; -1 when none ends there.</summary>
    private static int SentenceEnd(string text, int i, int end)
    {
        var mark = text[i];
        var wide = mark is (char)0x3002 or (char)0xFF01 or (char)0xFF1F;
        if (!wide && mark is not ('.' or '!' or '?'))
            return -1;
        var after = i + 1;
        while (after < end && Closers.Contains(text[after], StringComparison.Ordinal))
            after++;
        if (after >= end || (!wide && !char.IsWhiteSpace(text[after])) || (mark == '.' && OpensAList(text, i)))
            return -1;
        return after;
    }

    /// <summary>Whether the full stop at <paramref name="i"/> follows a number that opens its line, after any indentation.</summary>
    private static bool OpensAList(string text, int i)
    {
        var at = i - 1;
        while (at >= 0 && char.IsAsciiDigit(text[at]))
            at--;
        if (at == i - 1)
            return false;
        while (at >= 0 && text[at] == ' ')
            at--;
        return at < 0 || text[at] == '\n';
    }

    private static int Skip(string text, int at, int end)
    {
        while (at < end && char.IsWhiteSpace(text[at]))
            at++;
        return at;
    }
}
