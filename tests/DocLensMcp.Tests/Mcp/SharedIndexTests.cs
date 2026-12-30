using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// A shared index is synced consistently. Three real servers over one data directory, and so one
// index, load a corpus of 300 documents at the same moment, each reading sources the others are
// recording. It takes separate processes: SQLite's locks between them are what leave one looking a
// source up just before another records it. Each runs under a parent of its own, as the servers of
// three client sessions do, since a client keeps only its newest server of a corpus.
public sealed class SharedIndexTests
{
    private const int Notes = 300;

    private static string Note(int n) => $"# Note {n}\n\nThe first part of note {n}.\n\n## Detail\n\nThe detail of note {n}.\n";

    /// <summary>
    /// Every server loads, and each counts exactly the sources and sections one server alone counts. A
    /// server that looks a source up just before another records it neither fails its load nor records
    /// the source or its sections twice, or not at all.
    /// </summary>
    [Fact]
    public async Task ThreeServersSharingOneIndex_RecordEachSourceOnce_AndCountEverySectionExactly()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        for (var n = 1; n <= Notes; n++)
            corpus.WriteSource($"notes/note{n:D3}.md", Note(n));
        using var alone = new TestTools(corpus.Config, () => TestCorpus.FixedNow);
        var expected = TestCorpus.Data(await alone.LoadCorpusAsync(corpus.Root, null, CancellationToken.None))["counts"]!;
        expected["sources"]!.Value<int>().Should().Be(4 + Notes, "the handbook's four documents and the notes");
        // The race is a matter of timing, so it is run in three fresh indexes, giving a lost source three chances to show.
        for (var round = 0; round < 3; round++)
            await LoadTogetherAsync(corpus.Root, Path.Combine(corpus.DataDir, $"shared{round}"), expected);
    }

    /// <summary>
    /// Two servers one client starts on one folder, one set to leave a part of it out: while documents change, so both keep
    /// syncing, the first never answers from the part it leaves out nor counts it, and the other always finds it all.
    /// </summary>
    [Fact]
    public async Task ServersThatListOtherFiles_AnswerFromTheirOwn_WhileBothSync()
    {
        const int Each = 30;
        using var corpus = TestCorpus.CopyExample("handbook");
        for (var n = 0; n < Each; n++)
        {
            corpus.WriteSource($"public/p{n}.md", $"# Public {n}\n\nThe otter report {n} is public.\n");
            corpus.WriteSource($"private/p{n}.md", $"# Private {n}\n\nThe otter report {n} is private.\n");
        }
        using var part = new ServerProcess(corpus.Root, corpus.DataDir, new Dictionary<string, string?> { ["DOCLENS_EXCLUDE"] = "private/**" });
        using var whole = new ServerProcess(corpus.Root, corpus.DataDir);
        var servers = new[] { (Server: part, Sources: 4 + Each, Private: false), (Server: whole, Sources: 4 + 2 * Each, Private: true) };
        await Task.WhenAll(servers.Select(s => OneServerPerClientTests.InitializeAsync(s.Server)));

        for (var round = 0; round < 15; round++)
        {
            corpus.WriteSource($"private/p{round}.md", $"# Private {round}\n\nThe otter report {round} is private, revision {round}.\n");
            corpus.WriteSource($"public/p{round}.md", $"# Public {round}\n\nThe otter report {round} is public, revision {round}.\n");
            await Task.WhenAll(servers.Select(async s =>
            {
                var found = (await s.Server.CallAsync("search", new JObject { ["query"] = "otter report private", ["limit"] = 50 }))["data"]!;
                found["passages"]!.Concat(found["pointers"]!).Any(p => p["key"]!.Value<string>()!.StartsWith("private/", StringComparison.Ordinal))
                    .Should().Be(s.Private);
                (await s.Server.CallAsync("map", new JObject()))["data"]!["totals"]!["sources"]!.Value<int>().Should().Be(s.Sources);
            }));
        }

        foreach (var (server, _, _) in servers)
        {
            await server.CloseAsync();
            server.ExitCode.Should().Be(0);
        }
    }

    private static async Task LoadTogetherAsync(string corpus, string dataDir, JToken expected)
    {
        var servers = Enumerable.Range(0, 3).Select(_ => new ServerProcess(null, dataDir, ownParent: true)).ToList();
        try
        {
            // Each process started and answering first, so the loads begin together.
            foreach (var server in servers)
                await server.RequestAsync("initialize", TestCorpus.ParseJson(
                    """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"shared-index","version":"1"}}"""));
            using var start = new Barrier(servers.Count);
            var loads = await Task.WhenAll(servers.Select(server => Task.Run(async () =>
            {
                start.SignalAndWait();
                return await server.CallAsync("load_corpus", new JObject { ["corpusPath"] = corpus });
            })));
            loads.Should().OnlyContain(load => load["success"]!.Value<bool>(), "every server loads the corpus");

            foreach (var server in servers)
            {
                var counts = (await server.CallAsync("health_check", new JObject()))["data"]!["corpus"]!["counts"]!;
                counts.ToString(Newtonsoft.Json.Formatting.None).Should().Be(expected.ToString(Newtonsoft.Json.Formatting.None),
                    "each source and each section is recorded once");
            }
        }
        finally
        {
            foreach (var server in servers)
            {
                await server.CloseAsync();
                server.Dispose();
            }
        }
    }
}
