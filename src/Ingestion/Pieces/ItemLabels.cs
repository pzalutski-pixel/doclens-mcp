using System.Globalization;

namespace DocLensMcp.Ingestion;

/// <summary>
/// The label a piece of a numbered list item carries in search answers and the map: the item's number and the start of
/// its first sentence, <c>135. A behavior named like a library one.</c> A piece that starts in a numbered item is labelled
/// by it, by the outermost one where numbered items nest; any other by the first of the least nested numbered items that
/// start in it. When the piece also holds the items numbered on from that one in the same list, the label's number is
/// the range they make, <c>3–7.</c> A piece that holds no numbered item has no label.
/// </summary>
internal static class ItemLabels
{
    /// <summary>The most characters of an item's first sentence a label holds; a longer one is cut at a space and marked.</summary>
    public const int LeadLength = 60;

    /// <summary>How far past its marker an item is read for its first sentence.</summary>
    private const int LeadScan = 4 * LeadLength;

    private static readonly CodeRegions _noCode = new("", Array.Empty<CodeBlock>());

    /// <summary>The label of the piece from <paramref name="start"/> to <paramref name="end"/> of <paramref name="text"/>, or null when it has none.</summary>
    public static string? Of(string text, ListRegions lists, int start, int end)
    {
        var first = -1;
        foreach (var i in lists.Holding(start))
        {
            if (lists[i].Number != null)
                first = i;
        }
        if (first < 0)
        {
            foreach (var i in lists.Starting(start, end))
            {
                if (lists[i].Number != null && (first < 0 || lists[i].Depth < lists[first].Depth))
                    first = i;
            }
        }
        if (first < 0)
            return null;

        var number = lists[first].Number!.Value;
        var last = number;
        foreach (var i in lists.Starting(start, end))
        {
            if (i <= first || lists.Parent(i) != lists.Parent(first) || lists[i].Depth != lists[first].Depth)
                continue;
            if (lists[i].Number != last + 1)
                break;
            last++;
        }
        var numbers = last > number
            ? string.Create(CultureInfo.InvariantCulture, $"{number}–{last}.")
            : string.Create(CultureInfo.InvariantCulture, $"{number}.");
        var lead = Lead(text, lists[first]);
        return lead.Length == 0 ? numbers : numbers + " " + lead;
    }

    /// <summary>The start of an item's first sentence after its marker, on one line, cut at a space and marked when it is long.</summary>
    private static string Lead(string text, ListItem item)
    {
        var at = item.CharStart;
        var end = Math.Min(item.CharEnd, text.Length);
        while (at < end && text[at] is ' ' or '>')
            at++;
        while (at < end && char.IsAsciiDigit(text[at]))
            at++;
        if (at < end && text[at] is '.' or ')')
            at++;
        var scan = Math.Min(end, at + LeadScan);
        var sentences = SentenceBreaks.Sentences(text, at, scan, _noCode);
        if (sentences.Count == 0)
            return "";
        var (from, to) = sentences[0];
        var sentence = string.Join(' ', text[from..to].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (sentence.Length <= LeadLength)
            return sentence;
        var stop = sentence.LastIndexOf(' ', LeadLength);
        if (stop < LeadLength / 2)
            stop = char.IsHighSurrogate(sentence[LeadLength - 1]) ? LeadLength - 1 : LeadLength;
        return sentence[..stop] + "…";
    }
}
