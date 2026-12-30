using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// What load_corpus accepts from an agent. A corpusId names a folder in the data directory, so it is
// a file-name slug and nothing else (never a path that climbs out of the data directory or into the
// corpus, never a name the platform refuses), and the index file it names always lies in the data
// directory. A UNC or device path reaches another machine or a device, which an agent does not
// choose; a user who wants one sets DOCLENS_CORPUS_PATH.
public sealed class LoadArgumentTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>The fixture's own temp folder, which holds the corpus and the data directory side by side.</summary>
    private string Base => Path.GetDirectoryName(_handbook.Root)!;

    /// <summary>Every file under the fixture's temp folder that is not a document of the corpus or a file of the data directory.</summary>
    private List<string> Strays() => Directory.GetFiles(Base, "*", SearchOption.AllDirectories)
        .Where(f => !f.StartsWith(_handbook.DataDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        .Select(f => Path.GetRelativePath(Base, f).Replace('\\', '/'))
        .Where(f => !f.EndsWith(".md", StringComparison.Ordinal))
        .ToList();

    /// <summary>Ids that are no slug. The two that climb climb one level, out of the data directory and into the fixture's own folder, which the fixture deletes.</summary>
    public static TheoryData<string> NotASlug() => new()
    {
        "../elsewhere/escaped",
        "..\\elsewhere\\escaped",
        "a|b*c?<>",
        "planted/inside",
        ".hidden",
        "-dash-first",
        "two..dots",
        "dot-last.",
        "with space",
        "ünïcode",
        new string('a', 101),
        new string('a', 5000),
    };

    /// <summary>
    /// An id that climbs out of the data directory would write an index there, one naming the corpus
    /// would write an index into it, and one the platform refuses would fail as INTERNAL_ERROR. Each
    /// is INVALID_PARAMETER naming what a corpusId may be, and nothing is written anywhere.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotASlug))]
    public async Task ACorpusIdThatIsNoFileNameSlug_IsRefused_AndNothingIsWritten(string corpusId)
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);

        var error = TestCorpus.ErrorOf(await tools.LoadCorpusAsync(_handbook.Root, corpusId, CancellationToken.None), "INVALID_PARAMETER");

        error["message"]!.Value<string>().Should().StartWith("corpusId must be 1 to 100 letters, digits, '.', '_' or '-'");
        error["message"]!.Value<string>()!.Length.Should().BeLessThan(400, "the refused id is quoted as a label is");
        Strays().Should().BeEmpty("a refused id writes nothing outside the data directory");
        Directory.GetFileSystemEntries(_handbook.DataDir, "*", SearchOption.AllDirectories).Should().BeEmpty("and nothing inside it either");
        tools.IsLoaded.Should().BeFalse();
    }

    /// <summary>A corpusId that is an absolute path into the corpus meets the same refusal, and nothing is written there: an absolute path is no slug either.</summary>
    [Fact]
    public async Task ACorpusIdThatIsAPathIntoTheCorpus_IsRefused()
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);

        TestCorpus.ErrorOf(await tools.LoadCorpusAsync(_handbook.Root, Path.Combine(_handbook.Root, "planted"), CancellationToken.None),
            "INVALID_PARAMETER");

        Directory.GetFiles(_handbook.Root, "planted*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    /// <summary>A slug of up to 100 characters names the corpus's folder in the data directory, where the index lies.</summary>
    [Theory]
    [InlineData("my-index")]
    [InlineData("Team_Docs.v2")]
    [InlineData("0")]
    public async Task ACorpusIdThatIsAFileNameSlug_NamesAnIndexInTheDataDirectory(string corpusId)
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);

        var load = TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, corpusId, CancellationToken.None));

        var id = load["corpusId"]!.Value<string>()!;
        id.Should().MatchRegex($"^{corpusId.Replace(".", "\\.", StringComparison.Ordinal)}-[0-9a-f]{{8}}$");
        Path.GetDirectoryName(load["indexFile"]!.Value<string>()!.Replace('/', Path.DirectorySeparatorChar))
            .Should().Be(DataDirectory.CorpusFolder(_handbook.DataDir, id));
    }

    [Fact]
    public async Task ACorpusIdOfAHundredCharacters_IsAccepted()
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);

        var id = TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, "a" + new string('b', 99), CancellationToken.None))
            ["corpusId"]!.Value<string>()!;
        id.Should().HaveLength(109, "the hash of the corpus's folder follows the name");
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, id, CancellationToken.None))["corpusId"]!.Value<string>()
            .Should().Be(id, "the id an answer gives is a corpusId too");
    }

    /// <summary>
    /// A path that starts with two backslashes (a share, or a <c>?</c> or <c>.</c> device path) is
    /// refused from an agent, naming the setting a user sets instead. The device forms here name the
    /// fixture itself, so only the refusal keeps them from loading it.
    /// </summary>
    [Fact]
    public async Task AUncOrDevicePath_IsRefusedFromAnAgent_NamingTheSetting()
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        var paths = new[] { @"\\localhost\doclens-no-such-share\docs", @"\\?\" + _handbook.Root, @"\\.\" + _handbook.Root };

        foreach (var path in paths)
        {
            var error = TestCorpus.ErrorOf(await tools.LoadCorpusAsync(path, null, CancellationToken.None), "INVALID_PARAMETER");
            error["message"]!.Value<string>().Should().Contain("UNC or device path", path);
            error["hint"]!.Value<string>().Should().Contain("DOCLENS_CORPUS_PATH", path);
        }
        tools.IsLoaded.Should().BeFalse();
        Directory.GetFiles(_handbook.DataDir).Should().BeEmpty();
    }

    /// <summary>
    /// The NT spelling of a device path, <c>\??\</c>, and <c>/??/</c>, which Windows reads alike, is a
    /// device path too: <c>\??\UNC\host\share</c> would list a share over SMB, and <c>\??\</c> before a
    /// local path would load it. Both are refused before anything is read; the share here does not
    /// exist, and the connector the path would lead to is never made.
    /// </summary>
    [Fact]
    public async Task ADevicePathSpelledTheNtWay_IsRefusedFromAnAgent_BeforeAnythingIsRead()
    {
        var made = 0;
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, connectorFactory: path =>
        {
            made++;
            return new FileSystemConnector(path, TestConnectors.Settings());
        });
        var paths = new List<string> { @"\??\UNC\127.0.0.1\doclens-no-such-share\docs", @"\??\" + _handbook.Root, @"  \??\" + _handbook.Root };
        if (OperatingSystem.IsWindows())
            paths.AddRange(new[] { "/??/" + _handbook.Root.Replace('\\', '/'), @"/??\" + _handbook.Root, @"\??/" + _handbook.Root });

        foreach (var path in paths)
        {
            var error = TestCorpus.ErrorOf(await tools.LoadCorpusAsync(path, null, CancellationToken.None), "INVALID_PARAMETER");
            error["message"]!.Value<string>().Should().Contain("UNC or device path", path);
            error["hint"]!.Value<string>().Should().Contain("DOCLENS_CORPUS_PATH", path);
        }
        made.Should().Be(0, "a refused path reaches no connector");
        tools.IsLoaded.Should().BeFalse();
        Directory.GetFiles(_handbook.DataDir).Should().BeEmpty();
    }

    /// <summary>
    /// A corpusId Windows reserves for a device, in any case, with or without an extension, is no file
    /// name, and is refused naming the reserved names; a name that only begins like one is a name.
    /// </summary>
    [Theory]
    [InlineData("NUL")]
    [InlineData("con")]
    [InlineData("Prn")]
    [InlineData("AUX.v2")]
    [InlineData("COM1")]
    [InlineData("com9.db")]
    [InlineData("LPT1")]
    [InlineData("lpt9.index")]
    public async Task ACorpusIdThatIsAReservedDeviceName_IsRefused_AndNothingIsWritten(string corpusId)
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);

        var error = TestCorpus.ErrorOf(await tools.LoadCorpusAsync(_handbook.Root, corpusId, CancellationToken.None), "INVALID_PARAMETER");

        error["message"]!.Value<string>().Should().Be(
            $"corpusId '{corpusId}' is a name Windows reserves for a device: CON, PRN, AUX, NUL, COM1 to COM9 and LPT1 to LPT9, "
            + "in any case, with or without an extension");
        error["hint"]!.Value<string>().Should().Be("Leave corpusId out and one is derived from the corpus path.");
        Strays().Should().BeEmpty();
        Directory.GetFiles(_handbook.DataDir).Should().BeEmpty();
        tools.IsLoaded.Should().BeFalse();
    }

    [Theory]
    [InlineData("CONSOLE")]
    [InlineData("nullable")]
    [InlineData("COM10")]
    [InlineData("LPT12.v1")]
    [InlineData("aux-docs")]
    public async Task ACorpusIdThatOnlyBeginsLikeADeviceName_IsAName(string corpusId)
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);

        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, corpusId, CancellationToken.None))["corpusId"]!.Value<string>()
            .Should().StartWith(corpusId + "-");
    }

    /// <summary>The setting is the user's: on Windows, DOCLENS_CORPUS_PATH may name the corpus by its device path, and it loads.</summary>
    [Fact]
    public async Task ADevicePath_IsTheUsersToSet()
    {
        var path = OperatingSystem.IsWindows() ? @"\\?\" + _handbook.Root : _handbook.Root;
        using var tools = new TestTools(_handbook.Config with { CorpusPath = path }, () => TestCorpus.FixedNow);

        (await tools.ToolSet.AutoLoadAsync(CancellationToken.None)).Should().BeNull();

        tools.IsLoaded.Should().BeTrue();
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None))["documents"]!.Should().HaveCount(4);
    }
}
