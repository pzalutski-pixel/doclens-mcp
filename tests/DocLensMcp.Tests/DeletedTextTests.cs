using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// Text a document no longer holds is gone from the index's files after the sync that sees the change, not only from its
/// tables. Each test reads the raw bytes of every file in the corpus's folder while the server has them open. A word is
/// looked for by its later letters, because the full-text index leaves out the first letters a word shares with the one
/// before it.
/// </summary>
public sealed class DeletedTextTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private string Folder => DataDirectory.CorpusFolder(_corpus.DataDir, DataDirectory.CorpusIdFor(_corpus.Root));

    private string IndexFile => Directory.GetFiles(Folder, "index*.db").Single();

    /// <summary>What every file in the corpus's folder holds, one character a byte.</summary>
    private string RawBytes()
    {
        var all = new StringBuilder();
        foreach (var file in Directory.GetFiles(Folder))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            all.Append(Encoding.Latin1.GetString(bytes)).Append('\n');
        }
        return all.ToString();
    }

    /// <summary>Which of <paramref name="marks"/> the files hold, in any case.</summary>
    private List<string> Held(params string[] marks)
    {
        var bytes = RawBytes();
        return marks.Where(m => bytes.Contains(m, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private long IndexBytes => Length(IndexFile);

    private long LogBytes => Length(IndexFile + "-wal");

    /// <summary>A file's length as its handle gives it; a folder's listing can lag behind a file still open.</summary>
    private static long Length(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return stream.Length;
    }

    private static async Task SyncAsync(TestTools tools) => TestCorpus.Data(await tools.MapAsync("concise", 1, CancellationToken.None));

    /// <summary>The marked document: a word of its own in its front matter, its title, its sub-heading, its text and its list item's label.</summary>
    private const string Secret = """
        ---
        owner: Quizzaldrix
        ---
        # Vexillograph

        The vault opens with the phrase marmoset jackdaw umbrellabird.

        ## Zymurgorium

        1. Klipspringor is the second factor.

        """;

    private static readonly string[] _marks =
    {
        "quizzaldrix", "xillograph", "marmoset jackdaw umbrellabird", "brellabird", "murgorium", "lipspringor"
    };

    /// <summary>
    /// A document deleted, emptied, or edited until none of its words is left: a normal call later no file of the corpus's
    /// folder holds any of them, its vector cache among them, and the untouched documents are still found.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("---\nowner: nobody\n---\n# Opening hours\n\nThe office opens at nine.\n")]
    public async Task ADocumentsOldText_IsInNoFileOfTheCorpussFolder_AfterTheNextCall(string? after)
    {
        _corpus.WriteSource("secret.md", Secret);
        using var tools = FakeEmbedder.Tools(_corpus.Config, new FakeEmbedder());
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None);
        Held(_marks).Should().Equal(_marks, "the test can only prove an erasure by words it first finds");
        Directory.GetFiles(Folder, "vectors-*.db").Should().ContainSingle("the vectors of the pieces are kept beside the index");

        if (after == null)
            _corpus.DeleteSource("secret.md");
        else
            _corpus.WriteSource("secret.md", after);
        await SyncAsync(tools);
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None);

        Held(_marks).Should().BeEmpty();
        TestCorpus.Data(await tools.SearchAsync("heartbeats", null, null, CancellationToken.None))["passages"]![0]!["key"]!
            .Value<string>().Should().Be("docs/workers.md#Workers / Heartbeats@1");
    }

    /// <summary>A piece's text, title and heading are replaced one at a time; each old one goes with its own sync, and the rest stays.</summary>
    [Fact]
    public async Task OneEditAtATime_ErasesWhatThatEditReplaced()
    {
        _corpus.WriteSource("secret.md", Secret);
        using var tools = await _corpus.LoadedAsync();
        var text = Secret;
        var left = _marks.ToList();
        foreach (var (old, now, mark) in new[]
                 {
                     ("Quizzaldrix", "nobody", "quizzaldrix"), ("Vexillograph", "Opening hours", "xillograph"),
                     ("Zymurgorium", "Notes", "murgorium"), ("Klipspringor", "A key", "lipspringor")
                 })
        {
            text = text.Replace(old, now, StringComparison.Ordinal);
            _corpus.WriteSource("secret.md", text);
            await SyncAsync(tools);

            left.Remove(mark);
            Held(_marks).Should().Equal(left, $"only {old} was edited away by this sync");
        }
    }

    /// <summary>Markdown that cannot read a document beginning with a bang, and quotes it saying so, as a parser's message can.</summary>
    private sealed class QuotingMarkdown : IDocumentFormat
    {
        public string ContentType => "text/markdown";

        public StructuredDocument Parse(string text, CancellationToken cancellationToken) => text.StartsWith('!')
            ? throw new InvalidOperationException($"unexpected {text}")
            : new MarkdownFormat().Parse(text, cancellationToken);
    }

    /// <summary>What a failure stored of a document that was never read goes once the document is read.</summary>
    [Fact]
    public async Task AFailureThatQuotedTheDocument_IsErasedOnceTheDocumentIsRead()
    {
        _corpus.WriteSource("secret.md", "!marmoset jackdaw umbrellabird\n");
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, formats: new IDocumentFormat[] { new QuotingMarkdown() });
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        Held("jackdaw").Should().ContainSingle("the failure quotes the document");

        _corpus.WriteSource("secret.md", "# Opening hours\n\nThe office opens at nine.\n");
        await SyncAsync(tools);
        Held("jackdaw").Should().BeEmpty();
    }

    private static string Word(Random random) => string.Concat(Enumerable.Range(0, 16).Select(_ => (char)('a' + random.Next(26))));

    /// <summary>
    /// Sections of forty documents rewritten, added and dropped over many syncs, so rows move from page to page of the
    /// index. SQLite leaves a copy of a row it moves in the unused middle of a page, which overwriting deleted rows does not
    /// reach; writing the file again does. After every sync no word of a section that is gone is left.
    /// </summary>
    [Fact]
    public async Task ManyEdits_LeaveNoWordOfAnyOfThem()
    {
        var random = new Random(3);
        var filler = Enumerable.Range(0, 2000).Select(_ => Word(random)[..random.Next(3, 9)]).ToArray();
        var documents = Enumerable.Range(0, 40).Select(_ => Enumerable.Range(0, 6).Select(_ => Section()).ToList()).ToList();
        (string Mark, string Text) Section()
        {
            var mark = Word(random);
            var words = Enumerable.Range(0, random.Next(5, 200)).Select(_ => filler[random.Next(filler.Length)]);
            return (mark, $"The word {mark} and {string.Join(' ', words)}.");
        }
        void Write(int d) =>
            _corpus.WriteSource($"many/d{d:D2}.md", string.Join("\n\n", documents[d].Select((s, i) => $"## Section {i}\n\n{s.Text}")) + "\n");
        for (var d = 0; d < documents.Count; d++)
            Write(d);
        using var tools = await _corpus.LoadedAsync();

        var gone = new List<string>();
        for (var round = 0; round < 25; round++)
        {
            for (var edit = 0; edit < 8; edit++)
            {
                var d = random.Next(documents.Count);
                var sections = documents[d];
                var at = random.Next(sections.Count);
                gone.Add(sections[at].Mark);
                sections.RemoveAt(at);
                for (var added = random.Next(sections.Count < 3 ? 1 : 0, 3); added > 0; added--)
                    sections.Insert(random.Next(sections.Count + 1), Section());
                Write(d);
            }
            await SyncAsync(tools);
            var bytes = RawBytes();
            gone.Where(mark => bytes.Contains(mark[4..], StringComparison.Ordinal)).Should().BeEmpty($"after sync {round}");
            documents.SelectMany(s => s).Where(s => !bytes.Contains(s.Mark, StringComparison.Ordinal)).Should().BeEmpty("the sections there are stay");
        }
    }

    /// <summary>
    /// Three hundred edits of a small corpus, a sync after each, leave an index of the size a fresh one of the same documents has.
    /// </summary>
    [Fact]
    public async Task ThreeHundredEdits_LeaveAnIndexOfAFreshOnesSize()
    {
        var body = string.Join(' ', Enumerable.Repeat("The scheduler assigns each job to the first free worker.", 12));
        using (var tools = await _corpus.LoadedAsync())
        {
            for (var edit = 0; edit < 300; edit++)
            {
                _corpus.WriteSource("docs/workers.md", $"# Workers\n\n## Capacity {edit}\n\n{body}\n\n## Heartbeats\n\nRevision {edit}. {body}\n");
                await SyncAsync(tools);
            }
        }
        using var fresh = new TestTools(_corpus.Config with { DataDir = Path.Combine(_corpus.DataDir, "fresh") }, () => TestCorpus.FixedNow);
        TestCorpus.Data(await fresh.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        await SyncAsync(fresh);
        fresh.Dispose();

        var freshBytes = Length(Directory.GetFiles(DataDirectory.CorpusFolder(Path.Combine(_corpus.DataDir, "fresh"),
            DataDirectory.CorpusIdFor(_corpus.Root)), "index*.db").Single());
        IndexBytes.Should().BeLessThanOrEqualTo(freshBytes + freshBytes / 10);
    }

    /// <summary>
    /// An index too large for a call to write again: the sync that sees a document deleted overwrites its rows and empties
    /// the log, at the cost of the change, and the next load writes the file again, which gives the space back too.
    /// </summary>
    [Fact]
    public async Task ALargeIndex_IsErasedInPlaceByTheSync_AndWrittenAgainByTheNextLoad()
    {
        var random = new Random(5);
        var filler = Enumerable.Range(0, 4000).Select(_ => Word(random)[..random.Next(3, 9)]).ToArray();
        for (var d = 0; d < 12; d++)
        {
            _corpus.WriteSource($"large/d{d:D2}.md", string.Join("\n\n", Enumerable.Range(0, 220).Select(i =>
                $"## Section {i}\n\n{string.Join(' ', Enumerable.Range(0, 180).Select(_ => filler[random.Next(filler.Length)]))}.")));
        }
        _corpus.WriteSource("large/secret.md", Secret);
        long before, after;
        var now = TestCorpus.FixedNow;
        using (var tools = _corpus.NewTools(clock: () => now))
        {
            TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
            before = tools.Store.Bytes;
            before.Should().BeGreaterThan(TextErasure.RewrittenAtOnce, "the index is past what a call writes again");
            Held(_marks).Should().Equal(_marks);

            _corpus.DeleteSource("large/secret.md");
            _corpus.DeleteSource("large/d00.md");
            await SyncAsync(tools);

            Held(_marks).Should().BeEmpty();
            LogBytes.Should().Be(0);
            tools.Store.Scalar<int>("PRAGMA freelist_count").Should().BePositive("the call did not write the file again");
            now += TimeSpan.FromSeconds(1);
            await SyncAsync(tools);
            LogBytes.Should().BePositive("a call that finds nothing changed has nothing to erase, and leaves the log as it writes it");
        }
        using (var tools = await _corpus.LoadedAsync())
        {
            tools.Store.Scalar<int>("PRAGMA freelist_count").Should().Be(0);
            after = IndexBytes;
        }
        after.Should().BeLessThan(before - before / 20, "a twelfth of the text is gone");
    }

    /// <summary>A connection that reads the index until it is told to stop, as a server in the middle of a read does.</summary>
    private sealed class Reader : IDisposable
    {
        private readonly SqliteConnection _connection;

        public Reader(string file)
        {
            _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ConnectionString);
            _connection.Open();
            using var command = _connection.CreateCommand();
            command.CommandText = "BEGIN; SELECT count(*) FROM units";
            command.ExecuteScalar();
        }

        public void Dispose() => _connection.Dispose();
    }

    /// <summary>
    /// While another server reads the index its log cannot be emptied: the call still answers, one line says what is left
    /// to do, and the next sync does it though nothing changed since.
    /// </summary>
    [Fact]
    public async Task ALogInUse_IsEmptiedByTheNextSync_AndFailsNoCall()
    {
        _corpus.WriteSource("secret.md", Secret);
        var log = new FakeLog();
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow, log: log);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));
        using (new Reader(IndexFile))
        {
            _corpus.DeleteSource("secret.md");
            await SyncAsync(tools);
            Held(_marks).Should().NotBeEmpty("the log still holds the pages the reader may read");
        }
        log.Lines.Should().ContainSingle(l => l.StartsWith("Warning:", StringComparison.Ordinal)).Which.Should().Be(
            "Warning: index: text deleted from the documents is not yet erased from the index's file (another server kept its log in use); the next sync tries again");

        await SyncAsync(tools);
        Held(_marks).Should().BeEmpty();
    }

    /// <summary>What a server that ended could not erase is counted in the index, so the next server's load erases it.</summary>
    [Fact]
    public async Task WhatAServerThatEndedLeft_IsErasedByTheNextLoad()
    {
        _corpus.WriteSource("secret.md", Secret);
        using (var reader = await DeletedUnderAReaderAsync())
            Held(_marks).Should().NotBeEmpty();

        using var next = await _corpus.LoadedAsync();
        Held(_marks).Should().BeEmpty();
    }

    /// <summary>The marked document deleted by a server that then ends, while the reader returned keeps the log from being emptied.</summary>
    private async Task<Reader> DeletedUnderAReaderAsync()
    {
        using var tools = await _corpus.LoadedAsync();
        var reader = new Reader(IndexFile);
        _corpus.DeleteSource("secret.md");
        await SyncAsync(tools);
        return reader;
    }

    /// <summary>An index of another schema is emptied and built again, and the load leaves nothing it held in the file.</summary>
    [Fact]
    public async Task AnIndexBuiltAgain_HoldsNothingOfTheOneItReplaced()
    {
        using (await _corpus.LoadedAsync())
        {
        }
        using (var older = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexFile, Pooling = false }.ConnectionString))
        {
            older.Open();
            using var command = older.CreateCommand();
            command.CommandText = """
                UPDATE meta SET value = '27' WHERE key = 'schema_version';
                CREATE TABLE extra (id INTEGER PRIMARY KEY, text TEXT);
                INSERT INTO extra(text) VALUES ('marmoset jackdaw umbrellabird');
                CREATE TABLE dropped (id INTEGER PRIMARY KEY, text TEXT);
                INSERT INTO dropped(text) VALUES ('Quizzaldrix');
                DROP TABLE dropped;
                """;
            command.ExecuteNonQuery();
        }
        Held("marmoset jackdaw umbrellabird", "quizzaldrix").Should().HaveCount(2);

        using var tools = await _corpus.LoadedAsync();
        Held("marmoset jackdaw umbrellabird", "quizzaldrix").Should().BeEmpty();
    }

    /// <summary>
    /// A server whose lists name a piece another server deletes before its text is read answers without it, never with
    /// the piece's key and no text.
    /// </summary>
    [Fact]
    public async Task APieceDeletedWhileASearchRanksIt_IsNoPassage()
    {
        _corpus.WriteSource("docs/spare.md", "# Spare\n\nA spare worker sends heartbeats too.\n");
        using var other = await _corpus.LoadedAsync();
        var reranker = new FakeReranker
        {
            Score = (place, _) =>
            {
                if (place == 0)
                {
                    _corpus.DeleteSource("docs/spare.md");
                    SyncAsync(other).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                }
                return -place;
            }
        };
        using var tools = new TestTools(Composition.ForTests(_corpus.Config, time: TestCorpus.FixedTime, providers: TopicEmbedder.Providers(null, reranker)));
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        var found = TestCorpus.Data(await tools.SearchAsync("heartbeats", null, null, CancellationToken.None));

        reranker.Calls.Single().Should().HaveCount(2, "both pieces were ranked");
        found["passages"]!.Select(p => p["key"]!.Value<string>()).Should().Equal("docs/workers.md#Workers / Heartbeats@1");
        found["passages"]![0]!["text"]!.Value<string>().Should().NotBeEmpty();
    }
}
