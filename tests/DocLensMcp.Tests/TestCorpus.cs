using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A private copy of a fixture corpus and a private data directory under the temp folder, so no
/// test touches the source tree or another test's index. Disposal deletes both.
/// </summary>
internal sealed class TestCorpus : IDisposable
{
    /// <summary>Fixed clock so timestamps in the index are reproducible.</summary>
    public static readonly DateTimeOffset FixedNow = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The clock the server reads, stopped at <see cref="FixedNow"/>.</summary>
    public static TimeProvider FixedTime => new ClockTime(() => FixedNow);

    public string Name { get; }
    public string Root { get; }
    public string DataDir { get; }
    public DocLensConfig Config { get; }
    private readonly string _tempBase;
    private int _writes;

    private TestCorpus(string name, string tempBase, DocLensConfig config)
    {
        Name = name;
        _tempBase = tempBase;
        Root = Path.Combine(tempBase, "corpus");
        DataDir = Path.Combine(tempBase, "data");
        Config = config with { DataDir = DataDir };
    }

    /// <summary>The repository root, found by walking up from the test output to the solution file.</summary>
    public static string RepoRoot
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "DocLensMcp.slnx")))
                dir = Directory.GetParent(dir)?.FullName;
            return dir ?? throw new InvalidOperationException("Could not find DocLensMcp.slnx above the test output directory");
        }
    }

    /// <summary>Fixture corpora live once, under eval/fixtures.</summary>
    public static string FixturesDir => Path.Combine(RepoRoot, "eval", "fixtures");

    /// <summary>
    /// Turns JSON written with single quotes into JSON. A raw string literal cannot end in a quote
    /// character, so this spares assembling a request line that ends in one.
    /// </summary>
    public static string Compact(string singleQuotedJson) =>
        singleQuotedJson.Replace('\'', '"');

    public static TestCorpus Copy(string name = "scheduler", SyncMode sync = SyncMode.Strict, DocLensConfig? config = null)
    {
        var tempBase = Path.Combine(Path.GetTempPath(), "doclens-tests", Guid.NewGuid().ToString("N"));
        var corpus = new TestCorpus(name, tempBase, (config ?? new DocLensConfig()) with { Sync = sync });
        CopyDirectory(Path.Combine(FixturesDir, name, "corpus"), corpus.Root);
        Directory.CreateDirectory(corpus.DataDir);
        return corpus;
    }

    /// <summary>A private copy of one of the example corpora under <c>examples/</c>, loadable like a fixture.</summary>
    public static TestCorpus CopyExample(string name, SyncMode sync = SyncMode.Strict)
    {
        var tempBase = Path.Combine(Path.GetTempPath(), "doclens-tests", Guid.NewGuid().ToString("N"));
        var corpus = new TestCorpus(name, tempBase, new DocLensConfig() with { Sync = sync });
        CopyDirectory(Path.Combine(RepoRoot, "examples", name), corpus.Root);
        Directory.CreateDirectory(corpus.DataDir);
        return corpus;
    }

    /// <summary>
    /// A private copy of one of the eval fixtures under <c>tests/DocLensMcp.Tests/Eval</c>: its gold beside its
    /// corpus, so the copy's own directory, <see cref="FixtureDir"/>, is the fixture an eval is given.
    /// </summary>
    public static TestCorpus CopyEvalFixture(string name)
    {
        var tempBase = Path.Combine(Path.GetTempPath(), "doclens-tests", Guid.NewGuid().ToString("N"));
        var corpus = new TestCorpus(name, tempBase, new DocLensConfig());
        var fixture = Path.Combine(RepoRoot, "tests", "DocLensMcp.Tests", "Eval", name);
        CopyDirectory(Path.Combine(fixture, "corpus"), corpus.Root);
        File.Copy(Path.Combine(fixture, "gold.json"), Path.Combine(tempBase, "gold.json"));
        Directory.CreateDirectory(corpus.DataDir);
        return corpus;
    }

    /// <summary>The directory that holds the corpus and, for an eval fixture, its gold.</summary>
    public string FixtureDir => _tempBase;

    /// <summary>The corpus's own folder in the data directory.</summary>
    public string Folder => DataDirectory.CorpusFolder(DataDir, DataDirectory.CorpusIdFor(Root));

    /// <summary>
    /// The index of a server set as <paramref name="config"/> says, this copy's own settings when not given, its pieces cut
    /// approximately unless <paramref name="cut"/> says how.
    /// </summary>
    public string IndexFile(DocLensConfig? config = null, string? cut = null)
    {
        var location = CorpusLocation.Resolve(Root, null, DataDir).Location!;
        return Path.Combine(location.Folder, location.Index(config ?? Config, cut ?? PieceSizing.Approximate.Cut).FileName);
    }

    public string SourcePath(string sourceId) => Path.Combine(Root, sourceId.Replace('/', Path.DirectorySeparatorChar));

    public TestTools NewTools(Func<string, ISourceConnector>? connectorFactory = null, Func<DateTimeOffset>? clock = null) =>
        new(Config, clock ?? (() => FixedNow), connectorFactory);

    /// <summary>Tools with the corpus loaded.</summary>
    public async Task<TestTools> LoadedAsync()
    {
        var tools = NewTools();
        var load = ToJObject(await tools.LoadCorpusAsync(Root, null, CancellationToken.None));
        load["success"]!.Value<bool>().Should().BeTrue($"the fixture corpus must load; got {load}");
        return tools;
    }

    /// <summary>Reads an envelope back through <c>Json.WireOptions</c>, the options the server writes the wire with.</summary>
    public static JObject ToJObject(object envelope) =>
        ParseJson(JsonSerializer.Serialize(envelope, Json.WireOptions));

    /// <summary>
    /// Parses wire JSON with Newtonsoft's date detection off. JObject.Parse would turn
    /// "2026-09-18T12:00:00.000Z" into a DateTime that Value&lt;string&gt;() renders in the machine's
    /// culture, so no timestamp assertion could match. Every test parse goes through here.
    /// </summary>
    public static JObject ParseJson(string json) => (JObject)ParseJsonToken(json);

    /// <summary>The same reader for wire JSON whose root is an array, never <c>JArray.Parse</c>.</summary>
    public static JArray ParseJsonArray(string json) => (JArray)ParseJsonToken(json);

    private static JToken ParseJsonToken(string json)
    {
        using var reader = new Newtonsoft.Json.JsonTextReader(new StringReader(json))
        {
            DateParseHandling = Newtonsoft.Json.DateParseHandling.None
        };
        return JToken.Load(reader);
    }

    public static JToken Data(object envelope)
    {
        var json = ToJObject(envelope);
        json["success"].Should().NotBeNull("every envelope carries success");
        json["success"]!.Value<bool>().Should().BeTrue($"expected a success envelope; got {json}");
        return json["data"]!;
    }

    public static JToken Meta(object envelope)
    {
        var json = ToJObject(envelope);
        json["success"]!.Value<bool>().Should().BeTrue($"expected a success envelope; got {json}");
        return json["meta"]!;
    }

    public static JToken ErrorOf(object envelope, string expectedCode)
    {
        var json = ToJObject(envelope);
        json["success"].Should().NotBeNull();
        json["success"]!.Value<bool>().Should().BeFalse($"expected an error envelope; got {json}");
        json["error"]!["code"]!.Value<string>().Should().Be(expectedCode);
        return json["error"]!;
    }

    /// <summary>
    /// Writes a source and stamps it one second after the previous write. A document's time is the
    /// time of what it states, so fixture times stay as fixed as the clock while every write still
    /// changes the signal a sync reads.
    /// </summary>
    public void WriteSource(string sourceId, string content)
    {
        var path = SourcePath(sourceId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, FixedNow.AddSeconds(Interlocked.Increment(ref _writes)).UtcDateTime);
    }

    public string ReadSource(string sourceId) => File.ReadAllText(SourcePath(sourceId));

    public void DeleteSource(string sourceId) => File.Delete(SourcePath(sourceId));

    /// <summary>A fixture copied with every file stamped at <see cref="FixedNow"/>: what it states has the same time on every machine.</summary>
    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            var copy = Path.Combine(to, Path.GetFileName(file));
            File.Copy(file, copy);
            File.SetLastWriteTimeUtc(copy, FixedNow.UtcDateTime);
        }
        foreach (var dir in Directory.GetDirectories(from))
            CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    /// <summary>How long a fixture's delete waits out a lock before it reports one.</summary>
    public static readonly TimeSpan DeletePatience = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Deletes the corpus copy and its index. On Windows a just-closed store, antivirus scanning or
    /// the search indexer can hold a new file for over half a second under a full suite, so the
    /// delete retries with growing delays for <see cref="DeletePatience"/>. A file still held after
    /// that means a test left a session open, and the failure is thrown so the leak is visible.
    /// </summary>
    public void Dispose()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(_tempBase))
                    Directory.Delete(_tempBase, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (waited.Elapsed >= DeletePatience)
                {
                    throw new IOException(
                        $"{Name} fixture at {_tempBase} could not be deleted after {attempt} attempts in {waited.Elapsed.TotalSeconds:0.0} s "
                        + "(a TestTools or CorpusStore was left open): " + ex.Message, ex);
                }
                Thread.Sleep(Math.Min(50 * attempt, 500));
            }
        }
    }
}
