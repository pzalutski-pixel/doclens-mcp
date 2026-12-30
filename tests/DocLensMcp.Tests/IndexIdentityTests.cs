using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// An index is named by everything that decides what it holds: the folder it is of, however the folder is written, the
// include and exclude globs and the size limit, beside the build and the cut (IndexPerBuildTests, IndexPerCutTests). Servers
// that would fill an index alike share one; any others each keep their own, and none answers from another's documents.
public sealed class IndexIdentityTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private string Base => Path.GetDirectoryName(_handbook.Root)!;

    /// <summary>The corpus's settings with these DOCLENS_* values, read as the server reads its environment.</summary>
    private DocLensConfig Set(params (string Name, string Value)[] settings) =>
        DocLensConfig.Read(name => settings.Where(s => s.Name == name).Select(s => s.Value).SingleOrDefault()) with { DataDir = _handbook.DataDir };

    private async Task<JToken> LoadAsync(DocLensConfig config, string? path = null, string? corpusId = null)
    {
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        return TestCorpus.Data(await tools.LoadCorpusAsync(path ?? _handbook.Root, corpusId, CancellationToken.None));
    }

    /// <summary>
    /// One set of globs in another order, with spaces, written twice or as the defaults are, is one index; the second server
    /// reads nothing again.
    /// </summary>
    [Theory]
    [InlineData("DOCLENS_INCLUDE", "**/*.md,**/*.txt", " **/*.txt , **/*.md,**/*.txt")]
    [InlineData("DOCLENS_EXCLUDE", "memos/**,**/.*/**", "**/.*/**, memos/**")]
    [InlineData("DOCLENS_INCLUDE", "**/*.MD", "**/*.md")]
    [InlineData("DOCLENS_MAX_FILE_BYTES", "16777216", "")]
    public async Task SettingsThatListTheSameFiles_ShareAnIndex(string setting, string one, string other)
    {
        var first = await LoadAsync(Set((setting, one)));
        var second = await LoadAsync(other.Length == 0 ? Set() : Set((setting, other)));

        second["indexFile"].Should().BeEquivalentTo(first["indexFile"]);
        second["sync"]!["sourcesFetched"]!.Value<int>().Should().Be(0);
    }

    /// <summary>Any setting that decides which files are documents is another index in the corpus's one folder.</summary>
    [Fact]
    public async Task SettingsThatListOtherFiles_EachHaveAnIndex()
    {
        var loads = new[]
        {
            await LoadAsync(Set()), await LoadAsync(Set(("DOCLENS_INCLUDE", "**/*.md"))), await LoadAsync(Set(("DOCLENS_EXCLUDE", "memos/**"))),
            await LoadAsync(Set(("DOCLENS_EXCLUDE", "none"))), await LoadAsync(Set(("DOCLENS_MAX_FILE_BYTES", "700")))
        };

        loads.Select(l => l["indexFile"]!.Value<string>()).Should().OnlyHaveUniqueItems();
        loads.Select(l => l["corpusId"]!.Value<string>()).Distinct().Should().ContainSingle();
        Directory.GetFiles(_handbook.Folder, "index.*.db").Should().HaveCount(5);
        loads.Select(l => l["counts"]!["sources"]!.Value<int>()).Take(3).Should().Equal(4, 4, 3);
    }

    /// <summary>
    /// The folder reached through a link, a link above it, another case where the file system tells none apart, and with a
    /// separator at the end is one corpus with one index, and lists the same documents each time, one behind a link inside it
    /// among them.
    /// </summary>
    [Fact]
    public async Task OneFolder_HoweverItIsWritten_IsOneCorpus()
    {
        var problem = PlatformLinks.TryLinkDirectory(Path.Combine(Base, "link"), _handbook.Root)
            ?? PlatformLinks.TryLinkDirectory(Path.Combine(Base, "above"), Base)
            ?? PlatformLinks.TryLinkDirectory(Path.Combine(_handbook.Root, "a-link-inside"), Path.Combine(_handbook.Root, "memos"));
        try
        {
            if (problem != null)
            {
                PlatformLinks.RefusedByThePlatform(problem);
                return;
            }
            var first = await LoadAsync(_handbook.Config);
            var spellings = new List<string>
            {
                Path.Combine(Base, "link"), Path.Combine(Base, "above", "corpus"), _handbook.Root + Path.DirectorySeparatorChar,
                Path.Combine(_handbook.Root, "memos", "..")
            };
            if (OperatingSystem.IsWindows())
                spellings.Add(_handbook.Root.ToUpperInvariant());

            foreach (var spelling in spellings)
            {
                var load = await LoadAsync(_handbook.Config, spelling);
                load["indexFile"]!.Value<string>().Should().Be(first["indexFile"]!.Value<string>(), spelling);
                load["sync"]!["sourcesFetched"]!.Value<int>().Should().Be(0, spelling);
                load["sync"]!["sourcesRemoved"]!.Value<int>().Should().Be(0, spelling);
                load["counts"]!.ToString().Should().Be(first["counts"]!.ToString(), spelling);
            }
        }
        finally
        {
            foreach (var link in new[] { Path.Combine(Base, "link"), Path.Combine(Base, "above"), Path.Combine(_handbook.Root, "a-link-inside") })
            {
                if (Directory.Exists(link))
                    Directory.Delete(link);
            }
        }
    }

    /// <summary>
    /// Two folders given one corpusId are two corpora: each has a folder of its own in the data directory, named by the id and
    /// a hash of the corpus's folder, and each answers from its own documents. The id an answer gives opens the same corpus.
    /// </summary>
    [Fact]
    public async Task OneCorpusIdGivenToTwoFolders_IsTwoCorpora()
    {
        var other = Path.Combine(Base, "other");
        Directory.CreateDirectory(other);
        await File.WriteAllTextAsync(Path.Combine(other, "notes.md"), "# Notes\n\nThe queue drains oldest first.\n");

        var first = await LoadAsync(_handbook.Config, corpusId: "team");
        var second = await LoadAsync(_handbook.Config, other, "team");
        var again = await LoadAsync(_handbook.Config, corpusId: "team");
        var byItsId = await LoadAsync(_handbook.Config, corpusId: first["corpusId"]!.Value<string>());

        second["corpusId"]!.Value<string>().Should().StartWith("team-").And.NotBe(first["corpusId"]!.Value<string>());
        Path.GetDirectoryName(second["indexFile"]!.Value<string>()).Should().NotBe(Path.GetDirectoryName(first["indexFile"]!.Value<string>()));
        second["counts"]!["sources"]!.Value<int>().Should().Be(1);
        again["sync"]!["sourcesFetched"]!.Value<int>().Should().Be(0, "the second folder's load left the first's index as it was");
        again["counts"]!["sources"]!.Value<int>().Should().Be(4);
        byItsId["indexFile"]!.Value<string>().Should().Be(first["indexFile"]!.Value<string>());
    }

    /// <summary>
    /// The index of settings no server uses any more goes with the folder's next load once unwritten for 14 days; that of
    /// settings used yesterday stays.
    /// </summary>
    [Fact]
    public async Task AnIndexOfSettingsNoLongerUsed_GoesAfter14Days()
    {
        async Task<string> UnwrittenForAsync(int days, string excluded)
        {
            var file = (await LoadAsync(Set(("DOCLENS_EXCLUDE", excluded))))["indexFile"]!.Value<string>()!;
            File.SetLastWriteTimeUtc(file, TestCorpus.FixedNow.AddDays(-days).UtcDateTime);
            return file;
        }
        var stale = await UnwrittenForAsync(15, "memos/**");
        var recent = await UnwrittenForAsync(1, "runbooks/**");

        await LoadAsync(Set());

        File.Exists(stale).Should().BeFalse();
        File.Exists(recent).Should().BeTrue();
    }
}
