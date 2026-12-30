using System.Text.Json.Nodes;
using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// What cutting a large paragraph costs, and what happens when a call's time runs out while it is cut. A sentence too
/// large for a piece is cut at the limit, and asking whether the rest of it fits, or how much of it does, must not count
/// the whole rest each time: that is a cost that grows with the square of the paragraph, minutes for a megabyte under a
/// model's tokenizer. The cut checks the call's token before every count, so it stops within the call's time, and a
/// source that took the whole of two calls in a row is recorded as such, so the calls after them do not each spend their
/// time the same way.
/// </summary>
public sealed class CuttingCostTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static readonly string[] _words = { "contractor", "sponsor", "policy", "badge", "staging", "delta", "alpha" };

    /// <summary>One paragraph of <paramref name="words"/> words on one line, with no sentence end to cut at.</summary>
    private static string OneLine(int words) => string.Join(' ', Enumerable.Range(0, words).Select(i => _words[i % _words.Length]));

    /// <summary>
    /// A paragraph of a third of a megabyte with no sentence end, a table of twenty thousand rows, in Markdown and in HTML,
    /// and a code block of as many lines are each cut counting a bounded multiple of their text, not the rest of it for
    /// every piece nor a piece again for every row or line it takes; the pieces still fit and still join back into the text.
    /// </summary>
    [Theory]
    [InlineData("txt")]
    [InlineData("table")]
    [InlineData("html")]
    [InlineData("code")]
    public void ALargeParagraph_IsCutCountingAFewTimesItsText(string kind)
    {
        string Lines(Func<int, string> line) => string.Concat(Enumerable.Range(0, 20_000).Select(i => line(i) + "\n"));
        var document = kind switch
        {
            "txt" => new PlainTextFormat().Parse(OneLine(40_000)),
            "table" => new MarkdownFormat().Parse("| a | b |\n|---|---|\n" + Lines(i => $"| r{i} | v{i} |")),
            "html" => new HtmlFormat().Parse("<table><tr><th>a</th><th>b</th></tr>" + Lines(i => $"<tr><td>r{i}</td><td>v{i}</td></tr>") + "</table>"),
            _ => new MarkdownFormat().Parse("```\n" + Lines(i => $"r{i} = v{i}") + "```\n")
        };
        var counter = new CountingCounter();

        var pieces = new PieceCutter(new PieceSizing(counter, 400, null, "", "test")).Cut(document, "", CancellationToken.None);

        var cut = document.Sections.Sum(s => s.CharEnd - s.CharStart);
        pieces.Should().HaveCountGreaterThan(100);
        pieces.Should().OnlyContain(p => new ApproximateTokenCounter().Count(p.Text) <= 400);
        string.Concat(pieces.Select(p => p.Place.Joint + p.Text)).Should().Be(document.Sections.Single().Text);
        counter.Characters.Should().BeLessThan(40L * cut,
            $"cutting {cut} characters into {pieces.Count} pieces counted {counter.Characters}; the rest of the paragraph for every piece is about {(long)pieces.Count * cut / 2}");
    }

    /// <summary>A cut whose call is cancelled while it counts stops at the next count, rather than finishing the paragraph first.</summary>
    [Fact]
    public void ACutStopsAtTheNextCount_OnceTheCallIsCancelled()
    {
        var document = new PlainTextFormat().Parse(OneLine(40_000));
        using var call = new CancellationTokenSource();
        var counter = new CountingCounter { AtCount = 20, Then = call.Cancel };

        var cut = () => new PieceCutter(new PieceSizing(counter, 400, null, "", "test")).Cut(document, "", call.Token);

        cut.Should().Throw<OperationCanceledException>();
        counter.Calls.Should().Be(20, "no count is made once the call is cancelled");
    }

    /// <summary>
    /// The call's clock runs out while the first source it reads is cut. Once is no evidence, so the next call reads it
    /// again; when that call runs out on it too, it is recorded as a source two calls ran out of time on, under the
    /// version it was listed with: the call after goes past it without reading it and says so, and an edit reads it again.
    /// </summary>
    [Fact]
    public async Task ASourceThatTookTheWholeOfTwoCalls_IsRecorded_AndTheNextCallGoesOnPastIt()
    {
        var counter = new ExpiringTokens();
        using var tools = FakeEmbedder.Tools(_corpus.Config, new FakeEmbedder(counter: counter));
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        _corpus.WriteSource("notes/long.txt", OneLine(20_000) + "\n");

        await RunsOutAsync(tools, counter);
        counter.CallsAfterExpiry.Should().Be(0, "the cut stops at its next count once the call's time is up");
        tools.Corpus.Sources.Find("notes/long.txt").Should().BeNull("one call that ran out is no evidence against the source");

        var before = counter.Calls;
        await RunsOutAsync(tools, counter);
        counter.Calls.Should().BeGreaterThan(before, "the second call reads the source again");
        var signal = FileSystemConnector.Signal(new FileInfo(_corpus.SourcePath("notes/long.txt")));
        tools.Corpus.Sources.SignalsById()["notes/long.txt"].FailedSignal.Should().Be(signal);
        tools.Corpus.Sources.Find("notes/long.txt")!.Failure.Should().Contain("TimeoutException").And.Contain("ran out of time");

        counter.Stops = null;
        var calls = counter.Calls;
        var next = await tools.MapAsync(CancellationToken.None);
        counter.Calls.Should().Be(calls, "the next call does not read the source again while it has not changed");
        TestCorpus.Meta(next)["reasons"]!.Values<string>().Should().Contain("corpus-wide: 1 source took longer to read than two calls in a "
            + "row had; it is read again when it changes, when doclens is upgraded, or with load_corpus force: notes/long.txt");

        File.AppendAllText(_corpus.SourcePath("notes/long.txt"), "appended policy\n");
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        tools.Corpus.Units.LiveInSource("notes/long.txt").Should().NotBeEmpty("an edit reads it again, and this call has the time");
        tools.Corpus.Sources.Find("notes/long.txt")!.Failure.Should().BeNull();
    }

    /// <summary>A map call whose clock the counter runs out ten counts in, which answers by being cancelled.</summary>
    private static async Task RunsOutAsync(TestTools tools, ExpiringTokens counter)
    {
        var stopped = new ManualTimeProvider();
        (counter.Stops, counter.AtCount) = (stopped, counter.Calls + 10);
        using var runsOut = new CallBudget(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(600), stopped);
        var timedOut = () => tools.ToolSet.Operations.First(o => o.Definition.Name == "map")
            .ExecuteAsync(new ToolArguments(new JsonObject(), "map"), runsOut);
        await timedOut.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>The approximate count, keeping how many characters it was asked to count, and cancelling the call at one count when told to.</summary>
    private sealed class CountingCounter : ITokenCounter
    {
        private readonly ApproximateTokenCounter _inner = new();

        public long Characters { get; private set; }

        public int Calls { get; private set; }

        public int AtCount { get; init; } = -1;

        public Action? Then { get; init; }

        public int Count(ReadOnlySpan<char> text)
        {
            Characters += text.Length;
            if (++Calls == AtCount)
                Then?.Invoke();
            return _inner.Count(text);
        }
    }

    /// <summary>One token a word and two special ones, in a window of 512, running a call's clock out at one count when told to.</summary>
    private sealed class ExpiringTokens : IModelTokenCounter
    {
        public int TokenLimit => 512;

        public ManualTimeProvider? Stops { get; set; }

        public int AtCount { get; set; }

        public int Calls { get; private set; }

        public int CallsAfterExpiry { get; private set; }

        public int Count(ReadOnlySpan<char> text)
        {
            Calls++;
            if (Stops != null && Calls > AtCount)
                CallsAfterExpiry++;
            if (Stops != null && Calls == AtCount)
                Stops.Expire();
            var words = 0;
            var inWord = false;
            foreach (var c in text)
            {
                if (char.IsWhiteSpace(c))
                    inWord = false;
                else if (!inWord)
                    (inWord, words) = (true, words + 1);
            }
            return words + 2;
        }
    }
}
