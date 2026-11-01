using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Tests;

// The index is a cache of the sources, and a cache is rebuilt, never repaired. An index of another
// schema version is discarded and built again with one Information line saying why, and then
// answers as a fresh build does.
public sealed class IndexRebuildTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private string IndexFile => DataDirectory.IndexFile(DataDirectory.Resolve(_handbook.DataDir),
        DataDirectory.CorpusIdFor(Path.GetFullPath(_handbook.Root)), BuildIdentity.Current, PieceSizing.Approximate.Cut);

    private static readonly Regex _timestamp = new(@"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z", RegexOptions.Compiled);

    private static string Normalized(object envelope) =>
        _timestamp.Replace(TestCorpus.ToJObject(envelope).ToString(Newtonsoft.Json.Formatting.None), "<time>");

    private async Task<TestTools> LoadAsync(DocLensConfig? config = null, ILog? log = null)
    {
        var tools = new TestTools(config ?? _handbook.Config, () => TestCorpus.FixedNow, log: log);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        return tools;
    }

    private static async Task<string> AnswersAsync(TestTools tools) =>
        Normalized(await tools.MapAsync(CancellationToken.None))
        + Normalized(await tools.SearchAsync("contractors staging", null, null, CancellationToken.None));

    /// <summary>
    /// An index an older build left at schema version 1 or 20, holding section text the documents never held
    /// and a table this schema does not declare, is discarded on the next open: every answer is what a fresh
    /// build gives, and one line says why.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public async Task AnOlderIndex_IsRebuilt_AndAnswersAsAFreshBuildDoes(int version)
    {
        using (await LoadAsync())
        {
        }
        SqliteConnection.ClearAllPools();
        AsAnOlderBuildLeftIt(IndexFile, version,
            "CREATE TABLE undeclared (id TEXT PRIMARY KEY, text TEXT NOT NULL)",
            "UPDATE units SET text = 'A sentence the documents never held.' WHERE heading_path != ''");

        var log = new FakeLog();
        using var reopened = await LoadAsync(log: log);
        var answers = await AnswersAsync(reopened);
        using var fresh = await LoadAsync(_handbook.Config with { DataDir = Path.Combine(_handbook.DataDir, "fresh") });

        answers.Should().Be(await AnswersAsync(fresh), "a rebuilt index answers as a fresh build does");
        reopened.Store.Scalar<long>("SELECT count(*) FROM sqlite_master WHERE name = 'undeclared'").Should().Be(0,
            "a rebuild keeps nothing of the index it discarded");
        log.Lines.Where(l => l.StartsWith("Information: index: ", StringComparison.Ordinal)).Should().Equal(
            $"Information: index: {IndexFile.Replace('\\', '/')} was discarded and is rebuilt from the sources: "
            + $"it was built at schema version {version} and this doclens builds version {CorpusSchema.Version}");
    }

    /// <summary>An index this build left as it was is opened as it is: no line, nothing read again.</summary>
    [Fact]
    public async Task ACurrentIndex_IsKept_AndNothingIsReadAgain()
    {
        using (await LoadAsync())
        {
        }

        var log = new FakeLog();
        using var reopened = await LoadAsync(log: log);

        reopened.LastSyncReport!.SourcesSkipped.Should().Be(4, "no source was read again");
        log.Lines.Should().NotContain(l => l.StartsWith("Information: index: ", StringComparison.Ordinal));
    }

    /// <summary>The index an older build would have left at <paramref name="version"/>: the planted rows, stamped with that version.</summary>
    private static void AsAnOlderBuildLeftIt(string file, int version, params string[] planted)
    {
        using var raw = new SqliteConnection($"Data Source={file};Pooling=False");
        raw.Open();
        foreach (var sql in planted.Append($"UPDATE meta SET value = '{version}' WHERE key = 'schema_version'"))
        {
            using var command = raw.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
