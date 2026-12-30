using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A text longer than maxChars is never called complete: the answer says where it stops and which key reads on, and reading
/// on by the keys the answers give reaches the end of the document, the section, the piece or the lines asked for with every
/// line given once, whatever stands where the cut falls.
/// </summary>
public sealed class ACutTextTests : IDisposable
{
    private const string Family = "👩‍👩‍👧‍👦";

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    /// <summary>How an answer says where its text stops, and what reads on.</summary>
    private static readonly Regex _reason = new(@"^the text is cut at maxChars \d+: it stops (?<how>after|inside) line (?<line>\d+)[^;]*"
        + "(; a larger maxChars gives more)?(; get (?<key>.*) reads on)?$");

    private static string Numbered(int count, string line) =>
        string.Concat(Enumerable.Range(1, count).Select(n => line.Replace("#", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)));

    /// <summary>A document whose lines each differ, with runs of blank lines, a table, a code block, a line of emoji and one of 100,000 characters.</summary>
    private static string Long() =>
        "# Long\n\n\n\nLead.\n\n\n" + Numbered(60, "Paragraph # says this.\nAnd this, too, in #.\n\n\n")
        + "## Table\n\n| Plan | Price |\n|---|---|\n" + Numbered(200, "| plan# | #0 |\n")
        + "\n### Code\n\n```\n" + Numbered(80, "code #\n\n\n") + "```\n\n"
        + "## Wide\n\n" + string.Concat(Enumerable.Repeat(Family + " ", 400)).TrimEnd() + "\n\n" + string.Concat(Enumerable.Repeat("word ", 20_000)).TrimEnd()
        + "\n\nAfter the wide ones.\n\n## End\n\nThe end.\n";

    /// <summary>The lines of <paramref name="text"/> that are not blank, without the spaces at their ends.</summary>
    private static List<string> Filled(IEnumerable<string> text) => text.Select(line => line.TrimEnd()).Where(line => line.Length > 0).ToList();

    [Theory]
    [InlineData("docs/long.md", 1, 0)]
    [InlineData("docs/long.md#Long / Table", 2, 1)]
    [InlineData("docs/long.md#Long / Wide", 2, 2)]
    public async Task ReadingOnByTheKeysTheAnswersGive_GivesEveryLineOnce(string key, int level, int section)
    {
        var file = Long().Split('\n').ToList();
        file.RemoveAt(file.Count - 1);
        var heads = file.Select((line, i) => (line, i)).Where(l => l.line.StartsWith(new string('#', level) + " ", StringComparison.Ordinal)).Select(l => l.i + 1).ToList();
        // A section's text starts under its heading, which the answer names, and ends before the next of its level.
        var (first, last) = section == 0 ? (1, file.Count) : (heads[section - 1] + 1, heads[section] - 2);
        _corpus.WriteSource("docs/long.md", Long());
        using var tools = await _corpus.LoadedAsync();

        foreach (var cap in new[] { 200, 317, 1_001, 5_000, 20_000, 150_000 })
        {
            var (next, from) = ((string?)key, first);
            while (next != null)
            {
                var answer = await tools.GetAsync(next, cap, CancellationToken.None);
                var (data, meta) = (TestCorpus.Data(answer), TestCorpus.Meta(answer));
                var text = data["text"]!.Value<string>()!;
                text.Length.Should().BeLessThanOrEqualTo(cap);
                text.EnumerateRunes().Should().NotContain(Rune.ReplacementChar, "a cut never splits a surrogate pair");
                var cut = data["truncated"]!.Value<bool>();
                meta["completeness"]!.Value<string>().Should().Be(cut ? "best_effort" : "complete");
                if (!cut)
                {
                    Filled(text.Split('\n')).Should().Equal(Filled(file.GetRange(from - 1, last - from + 1)), $"{next} at {cap} is read to its end");
                    break;
                }

                var reason = _reason.Match(meta["reasons"]!.Values<string>().Should().ContainSingle().Which!);
                reason.Success.Should().BeTrue($"{meta["reasons"]} says where the text stops");
                var stop = int.Parse(reason.Groups["line"].Value, CultureInfo.InvariantCulture);
                if (data["lines"] is JObject lines)
                    lines["last"]!.Value<int>().Should().Be(stop, "lines cover what is given");
                var given = Filled(text.Split('\n'));
                var written = Filled(file.GetRange(from - 1, stop - from + 1));
                if (reason.Groups["how"].Value == "inside")
                {
                    written[^1].Length.Should().BeGreaterThan(cap, "only a line longer than the cap is given in part");
                    written[^1].Should().StartWith(given[^1]);
                    (written[^1], given[^1]) = ("", "");
                    if (section == 2 && stop == first + 1)
                        text.TrimEnd().Should().EndWith(" " + Family, "a cut never splits a character as a reader sees it");
                }
                given.Should().Equal(written, $"{next} at {cap} stops at line {stop}");
                next = reason.Groups["key"].Success ? reason.Groups["key"].Value : null;
                next.Should().Be(stop == last ? null : stop + 1 == last ? $"docs/long.md:{last}" : $"docs/long.md:{stop + 1}-{last}");
                from = stop + 1;
            }
        }
    }

    /// <summary>A piece that is cut reads on to its own last line, not the section's.</summary>
    [Fact]
    public async Task APieceThatIsCut_ReadsOnToItsOwnEnd()
    {
        _corpus.WriteSource("docs/long.md", Long());
        using var tools = await _corpus.LoadedAsync();
        var whole = TestCorpus.Data(await tools.GetAsync("docs/long.md#Table@2", null, CancellationToken.None));
        whole["truncated"]!.Value<bool>().Should().BeFalse();

        var answer = await tools.GetAsync("docs/long.md#Table@2", 200, CancellationToken.None);

        var stop = TestCorpus.Data(answer)["lines"]!["last"]!.Value<int>();
        TestCorpus.Meta(answer)["reasons"]!.Values<string>().Should().Equal(
            $"the text is cut at maxChars 200: it stops after line {stop}; get docs/long.md:{stop + 1}-{whole["lines"]!["last"]!.Value<int>()} reads on");
    }

    /// <summary>A key that names two sections, the first of them cut, is short of what it names in two ways, and each is told.</summary>
    [Fact]
    public async Task AnAmbiguousSectionThatIsCut_SaysBoth()
    {
        _corpus.WriteSource("docs/twice.md", "# Notes\n\n" + Numbered(100, "Note # of the first.\n") + "\n# Notes\n\nThe second.\n");
        using var tools = await _corpus.LoadedAsync();

        TestCorpus.Meta(await tools.GetAsync("docs/twice.md#Notes", 200, CancellationToken.None))["reasons"]!.Values<string>().Should().Equal(
            "the heading 'Notes' names 2 sections of docs/twice.md; the first of them is shown",
            "the text is cut at maxChars 200: it stops after line 11; get docs/twice.md:12-102 reads on");
    }

    /// <summary>A page's text is laid out from its markup, and the lines that read on are its file's: those after the last whose text was all given.</summary>
    [Fact]
    public async Task APageThatIsCut_ReadsOnFromTheFilesLines()
    {
        _corpus.WriteSource("page.html", "<h1>Page</h1>\n<div>\n" + Numbered(100, "<p>Paragraph # runs\nover two lines.</p>\n") + "</div>\n");
        _corpus.WriteSource("one-line.html", "<h1>Page</h1><div>" + Numbered(100, "<p>Paragraph # is here.</p>") + "</div>\n<p>Last.</p>\n");
        using var tools = await _corpus.LoadedAsync();

        var page = await tools.GetAsync("page.html", 200, CancellationToken.None);
        TestCorpus.Data(page)["text"]!.Value<string>().Should().EndWith("over two lines.\n\nParagraph 6 runs");
        TestCorpus.Meta(page)["reasons"]!.Values<string>().Should().Equal(
            "the text is cut at maxChars 200: it stops after line 13; get page.html:14-203 reads on");

        // All of the second page but its last paragraph stands on one line of its file.
        TestCorpus.Meta(await tools.GetAsync("one-line.html", 200, CancellationToken.None))["reasons"]!.Values<string>().Single()
            .Should().StartWith("the text is cut at maxChars 200: it stops inside line 1, leaving out ").And.EndWith("; a larger maxChars gives more; get one-line.html:2 reads on");
    }

    /// <summary>
    /// Text that cannot be traced to a line of its file, as one a character reference breaks, lies somewhere after the last
    /// that can: what reads on then goes to the file's end, so it is not left out.
    /// </summary>
    [Fact]
    public async Task APageWhoseLastTextCannotBeTraced_ReadsOnToTheFilesEnd()
    {
        _corpus.WriteSource("page.html", "<h1>Page</h1>\n" + Numbered(20, "<p>Paragraph # is here.</p>\n") + "<p>The last&#10;of them.</p>\n<!-- one -->\n<!-- two -->\n");
        using var tools = await _corpus.LoadedAsync();

        TestCorpus.Meta(await tools.GetAsync("page.html#Page", 200, CancellationToken.None))["reasons"]!.Values<string>().Should().Equal(
            "the text is cut at maxChars 200: it stops after line 10; get page.html:11-24 reads on");
    }

    /// <summary>At the most maxChars takes, no larger one is offered.</summary>
    [Fact]
    public async Task AtTheMostCharacters_NoLargerMaxCharsIsOffered()
    {
        _corpus.WriteSource("docs/huge.md", "# Huge\n\n" + new string('x', 250_000) + "\n\nEnd.\n");
        using var tools = await _corpus.LoadedAsync();

        TestCorpus.Meta(await tools.GetAsync("docs/huge.md:3-5", 1_000_000, CancellationToken.None))["reasons"]!.Values<string>().Should().Equal(
            "the text is cut at maxChars 200000: it stops inside line 3, leaving out 50000 characters; get docs/huge.md:4-5 reads on");
    }
}
