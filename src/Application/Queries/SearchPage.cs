using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>One ranked piece a page of a search may show: everything a passage of it, or a pointer to it, carries.</summary>
internal sealed record PageEntry(string Key, string Source, string Heading, string? Label, string? TableHeader, LineRange? Lines,
    DocumentFacts Facts, double Score, string Text);

/// <summary>A page of a search as it is answered: its passages, its pointers, and notes on why it holds fewer of either than asked.</summary>
internal sealed record PageCut(IReadOnlyList<SearchPassage> Passages, IReadOnlyList<SearchPointer> Pointers, IReadOnlyList<string> Notes);

/// <summary>
/// What one page of a search answers with. Its first entries, at most <see cref="Passages"/>, are passages, each piece
/// whole; the rest are pointers to the pieces after them, one line each, which get reads. An answer stays within about
/// <see cref="MaxTokens"/> tokens: the passages that would take it past that are given as pointers instead, and, should
/// the pointers alone not fit, the page ends early; a note says each. Sizes are counted as the answer is written, by
/// the rule <see cref="AnswerSize"/> states.
/// </summary>
internal static class SearchPage
{
    /// <summary>The most passages a page holds.</summary>
    public const int Passages = 8;

    /// <summary>How many pointers follow the passages on a page of the default size.</summary>
    public const int Pointers = 12;

    /// <summary>The default page: its passages and its pointers.</summary>
    public const int Entries = Passages + Pointers;

    /// <summary>About the most tokens one answer of a search takes.</summary>
    public const int MaxTokens = 4_000;

    /// <summary>The most characters a pointer's lead holds.</summary>
    public const int LeadLength = 120;

    /// <summary>The characters a passage takes besides its strings and facts: its field names, punctuation, line numbers and score.</summary>
    private const int PassageFields = 110;

    /// <summary>The characters a pointer takes besides its strings: its field names, punctuation, line numbers and flag.</summary>
    private const int PointerFields = 90;

    /// <summary>The characters the fields only some pieces have take besides their strings: their names and punctuation.</summary>
    private const int LabelField = 12, TableHeaderField = 17;

    /// <summary>
    /// The characters an answer's envelope takes besides its query, the reasons it is built with and its cursor: its fixed
    /// fields, counts and stated size, and the page's own notes.
    /// </summary>
    private const int EnvelopeFields = 700;

    /// <summary>
    /// How many characters a page's entries may take in an answer that carries <paramref name="query"/>,
    /// <paramref name="reasons"/> and a cursor of at most <paramref name="cursor"/> characters.
    /// </summary>
    public static int Room(string query, IEnumerable<string> reasons, int cursor) => MaxTokens * AnswerSize.CharactersPerToken
        - EnvelopeFields - AnswerSize.Characters(QuotedText.Of(query)) - reasons.Sum(r => AnswerSize.Characters(r) + 1) - cursor;

    /// <summary>
    /// The page <paramref name="entries"/> make in <paramref name="room"/> characters: the first of them as passages
    /// while each still fits with every entry after it given as a pointer, then the rest as pointers, ending early
    /// only when even the pointers do not fit. A page always shows its first entry.
    /// </summary>
    public static PageCut Cut(IReadOnlyList<PageEntry> entries, int room)
    {
        var pointers = entries.Select(Pointer).ToList();
        var sizes = pointers.Select(Size).ToList();
        // Each entry is counted with a comma after it.
        var used = sizes.Sum() + entries.Count;
        var passages = new List<SearchPassage>();
        var asked = Math.Min(Passages, entries.Count);
        while (passages.Count < asked)
        {
            var passage = Passage(entries[passages.Count]);
            var grows = Size(passage) - sizes[passages.Count];
            if (used + grows > room)
                break;
            used += grows;
            passages.Add(passage);
        }
        var shown = entries.Count;
        while (shown > Math.Max(passages.Count, 1) && used > room)
            used -= sizes[--shown] + 1;

        var notes = new List<string>();
        if (passages.Count < asked)
        {
            var moved = asked - passages.Count;
            notes.Add(Invariant($"{moved} of the first {asked} pieces ")
                + (moved == 1 ? "is a pointer rather than a passage" : "are pointers rather than passages")
                + Invariant($", to keep this answer within about {MaxTokens:N0} tokens; get reads each by its key"));
        }
        if (shown < entries.Count)
        {
            notes.Add(Invariant($"this page ends after {shown} of its {entries.Count} pieces, ")
                + Invariant($"to keep this answer within about {MaxTokens:N0} tokens; nextCursor goes on from there"));
        }
        return new PageCut(passages, pointers.Skip(passages.Count).Take(shown - passages.Count).ToList(), notes);
    }

    /// <summary>
    /// A pointer's lead: the first sentence of <paramref name="text"/>, as pieces are cut at sentences, on one line; when
    /// that is longer than <see cref="LeadLength"/> characters, as much of it as fits, ended at a space past half way
    /// when there is one, and marked as cut.
    /// </summary>
    public static (string Lead, bool Cut) Lead(string text)
    {
        var (start, end) = SentenceBreaks.Sentences(text, 0, text.Length).FirstOrDefault();
        var sentence = string.Join(' ', text[start..end].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (sentence.Length <= LeadLength)
            return (sentence, false);
        var stop = sentence.LastIndexOf(' ', LeadLength);
        if (stop < LeadLength / 2)
            stop = char.IsHighSurrogate(sentence[LeadLength - 1]) ? LeadLength - 1 : LeadLength;
        return (sentence[..stop], true);
    }

    private static SearchPassage Passage(PageEntry entry) =>
        new(entry.Key, entry.Source, entry.Heading, entry.Label, entry.Lines, entry.Facts, entry.Score, entry.TableHeader, entry.Text);

    private static SearchPointer Pointer(PageEntry entry)
    {
        var (lead, cut) = Lead(entry.Text);
        return new SearchPointer(entry.Key, entry.Heading, entry.Label, entry.Lines, lead, cut);
    }

    private static int Size(SearchPassage passage) => PassageFields + AnswerSize.Characters(passage.Key) + AnswerSize.Characters(passage.Source)
        + AnswerSize.Characters(passage.Heading) + Size(passage.Label, LabelField) + AnswerSize.Facts(passage.Facts)
        + Size(passage.TableHeader, TableHeaderField) + AnswerSize.Characters(passage.Text);

    private static int Size(SearchPointer pointer) => PointerFields + AnswerSize.Characters(pointer.Key) + AnswerSize.Characters(pointer.Heading)
        + Size(pointer.Label, LabelField) + AnswerSize.Characters(pointer.Lead);

    /// <summary>The characters a field only some pieces have takes, its name and punctuation with it; none when it is null, and left out.</summary>
    private static int Size(string? value, int field) => value == null ? 0 : field + AnswerSize.Characters(value);
}
