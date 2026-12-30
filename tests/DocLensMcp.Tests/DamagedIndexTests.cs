using DocLensMcp.Tests.Mcp;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// The index is a cache, so one whose file is damaged is built again from the documents, with one warning that names it: when
// a load meets the damage, wherever in the file it is, and when a call meets it in the index a server has open. It is
// emptied through SQLite, so another server with the file open is not harmed; and an index that cannot be built again is
// told of in the answer, with what to do.
public sealed class DamagedIndexTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public DamagedIndexTests()
    {
        for (var i = 0; i < 40; i++)
            _handbook.WriteSource($"notes/n{i:00}.md", $"# Note {i}\n\nThe otter of note {i} swims past the weir.\n");
    }

    public void Dispose() => _handbook.Dispose();

    /// <summary>What an agent reads of the corpus: its overview, a search by words and a document.</summary>
    private static async Task<string> AnswersAsync(McpHarnessOps ops)
    {
        var map = await ops.CallToolAsync("map");
        var search = await ops.CallToolAsync("search", new { query = "otter weir", limit = 30 });
        var get = await ops.CallToolAsync("get", new { key = "policies/access.md" });
        foreach (var answer in new[] { map, search, get })
            answer["success"]!.Value<bool>().Should().BeTrue($"got {answer}");
        return $"{map["data"]!["totals"]} {search["data"]!["passages"]} {get["data"]}";
    }

    private (TestTools Tools, McpHarnessOps Ops, FakeLog Log) Server()
    {
        var log = new FakeLog();
        var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, log: log);
        return (tools, new McpHarnessOps(Composition.ServerForTests(_handbook.Config, tools.ToolSet, log: log)), log);
    }

    private async Task<(TestTools Tools, McpHarnessOps Ops, FakeLog Log)> LoadedAsync()
    {
        var server = Server();
        (await server.Ops.CallToolAsync("load_corpus", new { corpusPath = _handbook.Root }))["success"]!.Value<bool>().Should().BeTrue();
        return server;
    }

    private static void Write(string file, Action<FileStream> change)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        change(stream);
    }

    private static readonly byte[] _garbage = Enumerable.Repeat((byte)0xFF, 40960).ToArray();

    private static void Damage(string file, string how) => Write(file, stream =>
    {
        switch (how)
        {
            case "its header":
                stream.Write(_garbage, 0, 100);
                break;
            case "its first tables":
                stream.Position = 4096;
                stream.Write(_garbage);
                break;
            case "its middle":
                stream.Position = stream.Length / 2 / 4096 * 4096;
                stream.Write(_garbage);
                break;
            case "cut short":
                stream.SetLength(stream.Length / 2);
                break;
            default:
                stream.SetLength(0);
                stream.Write("not a database"u8);
                break;
        }
    });

    private string Rebuilt => $"Warning: index: {CorpusLocation.Slashes(_handbook.IndexFile())} cannot be used and is built again from the documents: ";

    /// <summary>
    /// A load finds the index damaged: it answers as a healthy index does, one warning names the file, and the next load
    /// finds it whole.
    /// </summary>
    [Theory]
    [InlineData("its header")]
    [InlineData("its first tables")]
    [InlineData("its middle")]
    [InlineData("cut short")]
    [InlineData("no database")]
    public async Task ADamagedIndex_IsBuiltAgainByTheLoad(string how)
    {
        string healthy;
        var first = await LoadedAsync();
        using (first.Tools)
            healthy = await AnswersAsync(first.Ops);
        Damage(_handbook.IndexFile(), how);

        var (tools, ops, log) = await LoadedAsync();
        using (tools)
            (await AnswersAsync(ops)).Should().Be(healthy);

        log.Lines.Where(l => l.StartsWith("Warning: ", StringComparison.Ordinal)).Should().ContainSingle().Which.Should().StartWith(Rebuilt);
        var next = await LoadedAsync();
        using (next.Tools)
            next.Tools.LastSyncReport!.SourcesFetched.Should().Be(0);
        next.Log.Lines.Should().NotContain(l => l.StartsWith("Warning: ", StringComparison.Ordinal));
        Directory.GetFiles(_handbook.Folder).Should().OnlyContain(f => !f.EndsWith(IndexLock.AnewSuffix, StringComparison.Ordinal));
    }

    /// <summary>
    /// Every page but the first two tables' goes bad under a server that has the index open, and a document's change makes it
    /// read the file again: the call that meets the damage is answered all the same, and so is each one after it.
    /// </summary>
    [Fact]
    public async Task AnIndexDamagedUnderAServer_IsBuiltAgainByTheCallThatMeetsIt()
    {
        var (tools, ops, log) = await LoadedAsync();
        using var _ = tools;
        var healthy = await AnswersAsync(ops);
        tools.Store.EmptyLog().Should().BeTrue();
        // Another connection's write makes this server's read every page anew.
        using (var other = CorpusStore.Open(_handbook.IndexFile(), tools.Store.GetMeta("identity")!))
            other.SetMeta("note", "x");
        Damage(_handbook.IndexFile(), "its middle");

        (await AnswersAsync(ops)).Should().Be(healthy);
        (await AnswersAsync(ops)).Should().Be(healthy);

        log.Lines.Where(l => l.StartsWith("Warning: ", StringComparison.Ordinal)).Should().ContainSingle().Which.Should().StartWith(Rebuilt);
    }

    /// <summary>
    /// A server that builds a damaged index again does no harm to another that has it open: both answer as before, from the
    /// one file.
    /// </summary>
    [Fact]
    public async Task ADamagedIndexAnotherServerHasOpen_IsBuiltAgain_AndTheOtherAnswersOn()
    {
        var first = await LoadedAsync();
        using var _ = first.Tools;
        var healthy = await AnswersAsync(first.Ops);
        first.Tools.Store.EmptyLog().Should().BeTrue();
        Damage(_handbook.IndexFile(), "its first tables");

        var second = await LoadedAsync();
        using var __ = second.Tools;

        (await AnswersAsync(second.Ops)).Should().Be(healthy);
        (await AnswersAsync(first.Ops)).Should().Be(healthy);
        (await AnswersAsync(second.Ops)).Should().Be(healthy);
        second.Tools.Corpus.Index.FilePath.Should().Be(first.Tools.Corpus.Index.FilePath);
        first.Log.Lines.Concat(second.Log.Lines).Where(l => l.StartsWith("Warning: ", StringComparison.Ordinal)).Should().ContainSingle();
    }

    /// <summary>
    /// A server still reads an index whose header is damaged on disk, so this one cannot build it again: the load says which
    /// index, why and what to do, and so does each call after it. The other server answers on; once it is closed, the load
    /// builds the index.
    /// </summary>
    [Fact]
    public async Task ADamagedIndexAnotherServerKeeps_IsLeftToIt_AndTheAnswerSaysWhatToDo()
    {
        var first = await LoadedAsync();
        var healthy = await AnswersAsync(first.Ops);
        first.Tools.Store.EmptyLog().Should().BeTrue();
        Damage(_handbook.IndexFile(), "its header");
        var (tools, ops, _) = Server();
        using var __ = tools;

        var refused = await ops.CallToolAsync("load_corpus", new { corpusPath = _handbook.Root });

        refused["error"]!["code"]!.Value<string>().Should().Be(ErrorCodes.IndexLocked, $"got {refused}");
        refused["error"]!["message"]!.Value<string>().Should().Contain(CorpusLocation.Slashes(_handbook.IndexFile())).And.Contain("another doclens server");
        refused["error"]!["hint"]!.Value<string>().Should().Contain("Stop the other doclens servers");
        (await AnswersAsync(first.Ops)).Should().Be(healthy, "the other server is not harmed");

        first.Tools.Dispose();
        (await ops.CallToolAsync("load_corpus", new { corpusPath = _handbook.Root }))["success"]!.Value<bool>().Should().BeTrue();
        (await AnswersAsync(ops)).Should().Be(healthy);
    }

    /// <summary>A damaged index file that may not be written cannot be built again; the answer names it, says why, and what to do.</summary>
    [Fact]
    public async Task ADamagedIndexThatCannotBeWritten_IsNamedInTheAnswer()
    {
        using ((await LoadedAsync()).Tools)
        {
        }
        Damage(_handbook.IndexFile(), "its first tables");
        File.SetAttributes(_handbook.IndexFile(), FileAttributes.ReadOnly);
        var config = _handbook.Config with { CorpusPath = _handbook.Root };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        var ops = new McpHarnessOps(Composition.ServerForTests(config, tools.ToolSet, log: NullLog.Instance));
        try
        {
            await tools.ToolSet.AutoLoadAsync(CancellationToken.None);
            var error = (await ops.CallToolAsync("search", new { query = "otter" }))["error"]!;

            error["code"]!.Value<string>().Should().Be(ErrorCodes.CorpusNotLoaded);
            error["message"]!.Value<string>().Should().Contain(CorpusLocation.Slashes(_handbook.IndexFile())).And.Contain("readonly database");
            error["hint"]!.Value<string>().Should().Contain("DOCLENS_DATA_DIR").And.Contain("load_corpus");
        }
        finally
        {
            // On Linux and macOS SQLite makes the log beside a file with the file's own rights, so they are given back alike.
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(_handbook.IndexFile())!, Path.GetFileName(_handbook.IndexFile()) + "*"))
                File.SetAttributes(file, FileAttributes.Normal);
        }
        var loaded = await ops.CallToolAsync("load_corpus", new { corpusPath = _handbook.Root });
        loaded["success"]!.Value<bool>().Should().BeTrue($"its files may be written again; got {loaded}");
    }

    /// <summary>
    /// A damaged vector cache is emptied and made again where it lies, beside a server that has it open: its texts are
    /// embedded again, and both servers keep every vector.
    /// </summary>
    [Fact]
    public async Task ADamagedVectorCache_IsMadeAgain_BesideAServerThatHasItOpen()
    {
        var bound = TimeSpan.FromSeconds(30);
        var embedder = new FakeEmbedder();
        using var first = FakeEmbedder.Tools(_handbook.Config, embedder);
        TestCorpus.Data(await first.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        await first.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(bound);
        var cache = Path.Combine(_handbook.Folder, DataDirectory.VectorCacheFileName(embedder.Identity));
        using (var reader = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={cache};Pooling=False"))
        {
            reader.Open();
            using var empty = reader.CreateCommand();
            empty.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            empty.ExecuteNonQuery();
        }
        Damage(cache, "its first tables");
        var log = new FakeLog();
        var second = new FakeEmbedder();
        using var tools = FakeEmbedder.Tools(_handbook.Config, second, log: log);

        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(bound);

        log.Lines.Should().ContainSingle(l => l.StartsWith("Warning: ", StringComparison.Ordinal)).Which.Should()
            .StartWith($"Warning: vectors: {CorpusLocation.Slashes(cache)} could not be used").And.Contain("it is made again");
        second.Texts.Should().HaveCount(embedder.Texts.Count);
        foreach (var server in new[] { first, tools })
        {
            var vectors = TestCorpus.Data(await server.GetHealthCheckAsync(CancellationToken.None))["vectors"]!;
            vectors["waiting"]!.Value<int>().Should().Be(0);
        }
    }
}
