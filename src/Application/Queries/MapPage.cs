using DocLensMcp.Contracts;
using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// One line of the map: the key a cursor's digest names it by, what the answer says of it, a <see cref="MapFolder"/> or a
/// <see cref="MapDocument"/> without its headings, and the document's headings in order, or null when the map does not go
/// as deep.
/// </summary>
internal sealed record MapLine(string Key, object Entry, IReadOnlyList<MapHeading>? Headings = null);

/// <summary>
/// A page of the map as it is answered: its folders or documents, how many rows of the map it shows, and notes on where it
/// starts and stops.
/// </summary>
internal sealed record MapCut(IReadOnlyList<object> Entries, int Rows, IReadOnlyList<string> Notes);

/// <summary>
/// What one page of map answers with. The map is read as rows, each folder or document and then each of the document's
/// headings, and a page holds the rows from its cursor on while the answer stays within about <see cref="MaxTokens"/>
/// tokens, the size a page of search is held to; a document cut short goes on at the next page, which lists it again with
/// the rest of its headings. A note says where a page stopped, and where it opens inside a document. Sizes are counted as
/// the answer is written, by the rule <see cref="AnswerSize"/> states.
/// </summary>
internal static class MapPage
{
    /// <summary>About the most tokens one answer of map takes.</summary>
    public const int MaxTokens = SearchPage.MaxTokens;

    /// <summary>
    /// The characters an answer's envelope takes besides its corpus's id and path and the reasons it is built with: its
    /// fixed fields, totals, cursor and stated size, and its notes.
    /// </summary>
    private const int EnvelopeFields = 1_000;

    /// <summary>How many characters a page's lines may take in an answer about <paramref name="corpus"/> that carries <paramref name="reasons"/>.</summary>
    public static int Room(MapCorpus corpus, IEnumerable<string> reasons) => MaxTokens * AnswerSize.CharactersPerToken - EnvelopeFields
        - AnswerSize.Characters(QuotedText.Of(corpus.Id ?? "", QuotedText.Prose)) - AnswerSize.Characters(QuotedText.Of(corpus.Path, QuotedText.Prose))
        - reasons.Sum(r => AnswerSize.Characters(r) + 1);

    /// <summary>The keys of the rows of <paramref name="lines"/>, in order: a line's own, then each of its headings after a #.</summary>
    public static IEnumerable<string> Rows(IEnumerable<MapLine> lines) =>
        lines.SelectMany(line => (line.Headings ?? Array.Empty<MapHeading>()).Select(h => "#" + h.Heading).Prepend(line.Key));

    /// <summary>Whether <paramref name="lines"/> all fit one page of <paramref name="room"/> characters, headings and all.</summary>
    public static bool Fits(IEnumerable<MapLine> lines, int room)
    {
        foreach (var line in lines)
        {
            room -= Size(line) + (line.Headings?.Sum(Size) ?? 0);
            if (room < 0)
                return false;
        }
        return true;
    }

    /// <summary>
    /// The page of <paramref name="lines"/> that starts at row <paramref name="offset"/> in <paramref name="room"/>
    /// characters. A page always shows its first line and that line's first heading shown, so a page always moves on; a
    /// later line is listed only when its entry and its first heading both fit.
    /// </summary>
    public static MapCut Cut(IReadOnlyList<MapLine> lines, int offset, int room)
    {
        var (first, from) = Locate(lines, offset);
        var entries = new List<object>();
        var notes = new List<string>();
        if (from >= 0)
        {
            notes.Add(Invariant($"the first document goes on from its heading {from + 1} of {lines[first].Headings!.Count}, ")
                + "where the page before ended");
        }
        var used = 0;
        var rows = 0;
        string? stop = null;
        for (var l = first; l < lines.Count && stop == null; l++)
        {
            var line = lines[l];
            var all = line.Headings ?? Array.Empty<MapHeading>();
            var start = l == first ? Math.Max(from, 0) : 0;
            var entry = Size(line);
            if (entries.Count > 0 && used + entry + (all.Count > 0 ? Size(all[0]) : 0) > room)
            {
                stop = Invariant($"after {l} of the {lines.Count} {(line.Entry is MapFolder ? "folders" : "documents")}");
                break;
            }
            used += entry;
            // A document the page before cut short counted its own row there, so this page counts only its headings.
            if (l != first || from < 0)
                rows++;
            var headings = new List<MapHeading>();
            for (var h = start; h < all.Count; h++)
            {
                if (headings.Count > 0 && used + Size(all[h]) > room)
                {
                    stop = Invariant($"within document {l + 1} of {lines.Count}, after {h} of its {all.Count} headings");
                    break;
                }
                used += Size(all[h]);
                rows++;
                headings.Add(all[h]);
            }
            entries.Add(line is { Entry: MapDocument document, Headings: not null } ? document with { Headings = headings } : line.Entry);
        }
        if (stop != null)
            notes.Add(Invariant($"this page ends {stop}, to keep this answer within about {MaxTokens:N0} tokens; nextCursor goes on from there"));
        return new MapCut(entries, rows, notes);
    }

    /// <summary>
    /// The line whose rows hold row <paramref name="offset"/>, and which of its headings that row is, or -1 for the line's
    /// own row; past the last row, no line.
    /// </summary>
    private static (int Line, int Heading) Locate(IReadOnlyList<MapLine> lines, int offset)
    {
        var row = 0;
        for (var l = 0; l < lines.Count; l++)
        {
            var span = 1 + (lines[l].Headings?.Count ?? 0);
            if (offset < row + span)
                return (l, offset - row - 1);
            row += span;
        }
        return (lines.Count, -1);
    }

    /// <summary>The characters a folder or a document takes of an answer, its headings left out, with the comma after it.</summary>
    public static int Size(object entry) => entry switch
    {
        MapFolder f => AnswerSize.Item(AnswerSize.Field("folder", f.Folder), AnswerSize.Number("documents", f.Documents),
            f.Direct == null ? 0 : AnswerSize.Number("direct", f.Direct), AnswerSize.Number("pieces", f.Pieces),
            AnswerSize.Field("modified", f.Modified)),
        MapDocument d => AnswerSize.Item(AnswerSize.Field("source", d.Source), Label("title", d.Title), AnswerSize.Facts(d.Facts),
            AnswerSize.Number("lines", d.Lines), AnswerSize.Number("pieces", d.Pieces),
            d.Metadata == null ? 0
                : AnswerSize.List("metadata", d.Metadata.Select(p => AnswerSize.Characters(p.Key) + AnswerSize.Characters(QuotedText.Of(p.Value)) + 2)),
            d.Warnings == null ? 0
                : AnswerSize.List("warnings", d.Warnings.Select(w => AnswerSize.Characters(QuotedText.Of(w, QuotedText.Prose)) + 1))),
        _ => throw new ArgumentException($"No size for a line of the map of type {entry.GetType().Name}", nameof(entry))
    };

    /// <summary>The characters a line takes before any of its headings is listed.</summary>
    private static int Size(MapLine line) =>
        Size(line.Entry) + (line.Headings == null ? 0 : AnswerSize.List("headings", Array.Empty<int>()));

    private static int Size(MapHeading heading) => AnswerSize.Item(AnswerSize.Field("heading", heading.Heading),
        AnswerSize.Lines("lines", heading.Lines), AnswerSize.Number("pieces", heading.Pieces),
        heading.Items == null ? 0
            : AnswerSize.List("items", heading.Items.Select(i => AnswerSize.Item(AnswerSize.Number("position", i.Position), Label("label", i.Label)))));

    /// <summary>The characters a field that holds a label takes, the label cut to <see cref="QuotedText.Max"/> as the wire cuts it.</summary>
    private static int Label(string name, string text) => AnswerSize.Field(name, QuotedText.Of(text));
}
