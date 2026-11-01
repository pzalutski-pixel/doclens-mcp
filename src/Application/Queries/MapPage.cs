using DocLensMcp.Contracts;
using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// One document of the outline: its source id, its entry as map lists it with its headings left out, and its headings
/// in document order. A concise entry has none.
/// </summary>
internal sealed record OutlineDocument(string Source, object Entry, IReadOnlyList<MapHeading> Headings);

/// <summary>A page of the outline as it is answered: its documents, how many rows of the outline it shows, and notes on where it starts and stops.</summary>
internal sealed record MapCut(IReadOnlyList<object> Documents, int Rows, IReadOnlyList<string> Notes);

/// <summary>
/// What one page of map answers with. The outline is read as rows, each document and then each of its headings, and a
/// page holds the rows from its cursor on while the answer stays within about <see cref="MaxTokens"/> tokens, the size
/// a page of search is held to, and while it lists no more documents than the limit asks for; a document cut short
/// goes on at the next page, which lists it again with the rest of its headings. A note says where a page stopped and
/// why, and where it opens inside a document. Sizes are counted as the answer is written, by the rule
/// <see cref="AnswerSize"/> states.
/// </summary>
internal static class MapPage
{
    /// <summary>About the most tokens one answer of map takes.</summary>
    public const int MaxTokens = SearchPage.MaxTokens;

    /// <summary>The characters a heading takes besides its strings: its field names, punctuation, line numbers and piece count.</summary>
    private const int HeadingFields = 70;

    /// <summary>The characters the list of a heading's numbered items takes besides its items.</summary>
    private const int ItemsField = 11;

    /// <summary>The characters a numbered item takes besides its label: its field names, punctuation and position.</summary>
    private const int ItemFields = 30;

    /// <summary>The characters a document takes besides its strings and headings: its field names and punctuation.</summary>
    private const int DocumentFields = 80;

    /// <summary>The characters a concise document takes besides its strings: its field names, punctuation and warning count.</summary>
    private const int ConciseFields = 50;

    /// <summary>
    /// The characters an answer's envelope takes besides its corpus and the reasons it is built with: its fixed fields,
    /// totals, cursor and stated size, and the page's own notes.
    /// </summary>
    private const int EnvelopeFields = 1_100;

    /// <summary>How many characters a page's documents may take in an answer about <paramref name="corpus"/> that carries <paramref name="reasons"/>.</summary>
    public static int Room(MapCorpus corpus, IEnumerable<string> reasons) => MaxTokens * AnswerSize.CharactersPerToken - EnvelopeFields
        - AnswerSize.Characters(QuotedText.Of(corpus.Id ?? "", QuotedText.Prose)) - AnswerSize.Characters(QuotedText.Of(corpus.Path, QuotedText.Prose))
        - reasons.Sum(r => AnswerSize.Characters(r) + 1);

    /// <summary>
    /// The page of <paramref name="outline"/> that starts at row <paramref name="offset"/> in <paramref name="room"/>
    /// characters and lists at most <paramref name="limit"/> documents. A page always shows its first document and that
    /// document's first heading shown, so a page always moves on; a later document is listed only when its entry and its
    /// first heading both fit.
    /// </summary>
    public static MapCut Cut(IReadOnlyList<OutlineDocument> outline, int offset, int limit, int room)
    {
        var (first, from) = Locate(outline, offset);
        var documents = new List<object>();
        var notes = new List<string>();
        if (from >= 0)
            notes.Add(Invariant($"the first document goes on from its heading {from + 1} of {outline[first].Headings.Count}, where the page before ended"));
        var used = 0;
        var rows = 0;
        string? stop = null;
        for (var d = first; d < outline.Count && stop == null; d++)
        {
            var document = outline[d];
            var start = d == first ? Math.Max(from, 0) : 0;
            if (documents.Count == limit)
            {
                stop = Invariant($"this page ends after {d} of the {outline.Count} documents, as limit asks; nextCursor goes on from there");
                break;
            }
            var entry = Size(document.Entry) + 1;
            var opening = start < document.Headings.Count ? Size(document.Headings[start]) + 1 : 0;
            if (documents.Count > 0 && used + entry + opening > room)
            {
                stop = Ended(Invariant($"after {d} of the {outline.Count} documents"), document);
                break;
            }
            used += entry;
            // A document the page before cut short counted its own row there, so this page counts only its headings.
            if (d != first || from < 0)
                rows++;
            var headings = new List<MapHeading>();
            for (var h = start; h < document.Headings.Count; h++)
            {
                var size = Size(document.Headings[h]) + 1;
                if (headings.Count > 0 && used + size > room)
                {
                    stop = Ended(Invariant($"within document {d + 1} of {outline.Count}, after {h} of its {document.Headings.Count} headings"), document);
                    break;
                }
                used += size;
                rows++;
                headings.Add(document.Headings[h]);
            }
            documents.Add(document.Entry is MapDocument full ? full with { Headings = headings } : document.Entry);
        }
        if (stop != null)
            notes.Add(stop);
        return new MapCut(documents, rows, notes);
    }

    /// <summary>The note on a page that ended to stay within its size, <paramref name="where"/> it ended.</summary>
    private static string Ended(string where, OutlineDocument next) =>
        Invariant($"this page ends {where}, to keep this answer within about {MaxTokens:N0} tokens; nextCursor goes on from there")
        + (next.Entry is MapDocument ? "; detail=concise lists more documents to a page" : "");

    /// <summary>
    /// The document whose rows hold row <paramref name="offset"/>, and which of its headings that row is, or -1 for the
    /// document's own row; past the last row, no document.
    /// </summary>
    private static (int Document, int Heading) Locate(IReadOnlyList<OutlineDocument> outline, int offset)
    {
        var row = 0;
        for (var d = 0; d < outline.Count; d++)
        {
            var span = 1 + outline[d].Headings.Count;
            if (offset < row + span)
                return (d, offset - row - 1);
            row += span;
        }
        return (outline.Count, -1);
    }

    private static int Size(object entry) => entry switch
    {
        MapDocument d => DocumentFields + AnswerSize.Characters(d.Source) + Quoted(d.Title) + Quoted(d.Status)
            + d.Metadata.Sum(p => AnswerSize.Characters(p.Key) + Quoted(p.Value) + 2)
            + d.Warnings.Sum(w => AnswerSize.Characters(QuotedText.Of(w, QuotedText.Prose)) + 1),
        MapDocumentConcise c => ConciseFields + AnswerSize.Characters(c.Source) + Quoted(c.Title) + Quoted(c.Status),
        _ => throw new ArgumentException($"No size for an outline entry of type {entry.GetType().Name}", nameof(entry))
    };

    private static int Size(MapHeading heading) => HeadingFields + AnswerSize.Characters(heading.Heading)
        + (heading.Items is { } items ? ItemsField + items.Sum(i => ItemFields + Quoted(i.Label)) : 0);

    /// <summary>The characters a label takes as the wire writes it, cut to <see cref="QuotedText.Max"/>; four for a null.</summary>
    private static int Quoted(string? label) => AnswerSize.Characters(label == null ? null : QuotedText.Of(label));
}
