using System.Globalization;
using System.Text;
using DocLensMcp.Ingestion;
using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// As much of a text as an answer gives, and, when that is not all of it, the last line of the file it holds text from, null
/// when that cannot be told, and why: where it stops and what reads on.
/// </summary>
internal sealed record TextCut(string Text, int? Through, string? Shortfall);

/// <summary>
/// The text of a document, a section, a piece or a range of lines as get gives it, and for each of its lines the first and
/// the last line of the file it came from, or none, or untraced, as <see cref="SourceLines"/> marks them, so an answer that
/// cannot give all of it says from which line of the file to read on.
/// </summary>
internal sealed record CitedText(string Text, IReadOnlyList<(int First, int Last)> Lines)
{
    /// <summary>The fewest and the most characters of a text a caller may ask for.</summary>
    public const int Least = 200, Most = 200_000;

    /// <summary>A run of a text, the whitespace before it, and where each of its lines came from.</summary>
    private readonly record struct Part(string Joint, string Text, IReadOnlyList<(int First, int Last)> Lines);

    /// <summary>
    /// The text of <paramref name="sections"/> as the document reads: each section's heading and then its pieces, but for the
    /// first one's heading unless <paramref name="headed"/>.
    /// </summary>
    public static CitedText Of(IReadOnlyList<DocumentSection> sections, bool headed) =>
        Joined(sections.SelectMany((section, i) => PartsOf(section, headed || i > 0)));

    /// <summary>The text of one piece.</summary>
    public static CitedText Of(UnitRow piece) => Joined(new[] { PartOf("", piece) });

    /// <summary>Lines <paramref name="range"/> of a file, whose lines are <paramref name="file"/>.</summary>
    public static CitedText Of(IReadOnlyList<string> file, LineRange range) =>
        Joined(Enumerable.Range(range.First, range.Last - range.First + 1)
            .Select(line => new Part("\n", file[line - 1], new[] { (line, line) })));

    private static IEnumerable<Part> PartsOf(DocumentSection section, bool headed)
    {
        if (headed && section.Heading.Length > 0)
        {
            // Where a heading of several lines ends is known only of a section with no other line of the file.
            var lines = section.Lines is not { } own ? (SourceLines.Untraced, SourceLines.Untraced)
                : (own.First, section.Pieces.All(p => p.Lines == null) ? own.Last : own.First);
            yield return new Part("\n\n", section.Heading, new[] { lines });
        }
        foreach (var piece in section.Pieces.Where(p => p.Text.Length > 0))
            yield return PartOf(piece == section.Pieces[0] ? "\n\n" : piece.Joint, piece);
    }

    private static Part PartOf(string joint, UnitRow piece) =>
        new(joint, piece.Text, SourceLines.Read(piece.Lines, piece.LineMap, piece.Text.Count(c => c == '\n') + 1));

    /// <summary>
    /// The parts one after another, each after its joint but the first. A joint that ends no line puts the part's first line
    /// on the text's last.
    /// </summary>
    private static CitedText Joined(IEnumerable<Part> parts)
    {
        var (text, lines) = (new StringBuilder(), new List<(int First, int Last)>());
        foreach (var part in parts)
        {
            var ended = part.Joint.Count(c => c == '\n');
            if (lines.Count > 0)
            {
                text.Append(part.Joint);
                lines.AddRange(Enumerable.Repeat((SourceLines.None, SourceLines.None), Math.Max(0, ended - 1)));
            }
            var goesOn = lines.Count > 0 && ended == 0;
            if (goesOn)
            {
                var (before, after) = (lines[^1], part.Lines[0]);
                lines[^1] = before.First == SourceLines.None ? after
                    : after.First == SourceLines.None ? before
                    : (Math.Min(before.First, after.First), Math.Max(before.Last, after.Last));
            }
            text.Append(part.Text);
            lines.AddRange(part.Lines.Skip(goesOn ? 1 : 0));
        }
        return new CitedText(text.ToString(), lines);
    }

    /// <summary>
    /// The last line of a file of <paramref name="fileLines"/> lines that may hold any of the text: the last it came from, or,
    /// when it ends in text that cannot be traced, the file's last.
    /// </summary>
    public int? End(int? fileLines) =>
        Lines.LastOrDefault(l => l.First != SourceLines.None).First == SourceLines.Untraced ? fileLines
            : Lines.Select(l => l.Last).DefaultIfEmpty().Max();

    /// <summary>
    /// The text whole when it fits in <paramref name="cap"/> characters. Else as much of it as reading on from a line of the
    /// file neither skips nor repeats: up to the last place that fits where the text goes on with a later line of the file
    /// than any before it; or, when what comes next is alone longer than the cap, as a long line is, as much of that as fits,
    /// ending between two characters as a reader sees them. The reason names the lines of <paramref name="id"/> that read on,
    /// to <paramref name="end"/>, the last that may hold any of the text.
    /// </summary>
    public TextCut Cut(int cap, string id, int? end)
    {
        if (Text.Length <= cap)
            return new TextCut(Text, null, null);

        // The text up to stop goes no further than line whole; what comes next starts at from, on line first.
        var (stop, whole, from, first) = (0, 0, 0, 0);
        // What is read so far ends at edge and goes no further than line through.
        var (edge, through, at) = (0, 0, 0);
        foreach (var line in Lines)
        {
            if (through > 0 && line.First > through)
            {
                if (edge > cap)
                    break;
                (stop, whole, from, first) = (edge, through, at, line.First);
            }
            var feed = Text.IndexOf('\n', at);
            var ends = feed < 0 ? Text.Length : feed;
            if (first == 0 && line.First > 0)
                first = line.First;
            through = Math.Max(through, line.Last);
            if (line.First != SourceLines.None || ends > at)
                edge = ends;
            at = ends + 1;
        }

        var inside = Fit(Text, from, cap);
        if (stop > 0 && (edge - from <= cap || inside == from))
            return new TextCut(Text[..stop], whole, Shortfall(Invariant($"stops after line {whole}"), whole));
        var where = through == 0 ? "stops"
            : first == through ? Invariant($"stops inside line {through}")
            : Invariant($"stops inside lines {first}-{through}");
        return new TextCut(Text[..inside], through == 0 ? null : through,
            Shortfall(where + Invariant($", leaving out {edge - inside} characters") + (cap < Most ? "; a larger maxChars gives more" : ""), through));

        string Shortfall(string stops, int given) => Invariant($"the text is cut at maxChars {cap}: it {stops}")
            + (given > 0 && given < end
                ? $"; get {new SourceKey(id, null) { Lines = new LineRange(given + 1, end.Value) }.Format()} reads on" : "");
    }

    /// <summary>
    /// How far <paramref name="text"/> is read from <paramref name="from"/> on, one character as a reader sees it at a time,
    /// without going past the first <paramref name="cap"/>.
    /// </summary>
    private static int Fit(string text, int from, int cap)
    {
        var at = from;
        while (at < cap && at + StringInfo.GetNextTextElementLength(text.AsSpan(at)) is var next && next <= cap)
            at = next;
        return at;
    }
}
