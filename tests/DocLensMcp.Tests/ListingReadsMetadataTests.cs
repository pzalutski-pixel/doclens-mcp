using FluentAssertions;

namespace DocLensMcp.Tests;

// A listing reads metadata only. A walk that opens every file twice, once to learn whether it is a
// link and once to ask whether the link leaves the corpus, takes 0.3 s growing to 1.0 s at 5,000
// documents. A file's link status is its directory entry's attributes; only a reparse point or a
// symlink is resolved, and no file is opened to be listed. What proves it is what a listing does
// with files nobody can open, not what its source text says.
public sealed class ListingReadsMetadataTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>
    /// Two hundred files nobody can open, with any access, are all listed with their signals and
    /// nothing said: a walk that opened a file to list it, even to ask where a link leads with no
    /// access, would meet the refusal. On Windows each file is marked for deletion while a handle holds
    /// it open, which refuses every later open yet leaves the entry listed (a lock with no sharing does
    /// not refuse an open that asks for no access, so it cannot prove this); elsewhere each file's mode
    /// is none, which refuses every open by a user who is not root.
    /// </summary>
    [Fact]
    public async Task EveryFileNoOneCanOpen_IsStillListed_BecauseListingOpensNoFile()
    {
        for (var i = 0; i < 200; i++)
            _handbook.WriteSource($"many/d{i / 50}/f{i:D3}.md", $"# F {i}\n\nBody {i}.\n");
        var files = Directory.EnumerateFiles(_handbook.Root, "*.md", SearchOption.AllDirectories).ToList();
        var expected = files
            .Select(f => (Id: Path.GetRelativePath(_handbook.Root, f).Replace('\\', '/'), Signal: FileSystemConnector.Signal(new FileInfo(f))))
            .OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        using var connector = new FileSystemConnector(_handbook.Root, TestConnectors.Settings());

        SourceListing listing;
        using (Unopenable.Make(files))
        {
            Unopenable.RefusesEveryOpen(files[0]).Should().BeTrue("the probe must refuse an open that asks for no access, or it proves nothing");
            listing = await connector.ListAsync(CancellationToken.None);
        }

        listing.Items.Select(i => (i.Id, i.Signal)).Should().Equal(expected);
        listing.Items.Count(i => i.Id.StartsWith("many/", StringComparison.Ordinal)).Should().Be(200);
        listing.Warnings.Should().BeEmpty("no file was refused, because none was opened");
        listing.Incomplete.Should().BeFalse();
    }

    /// <summary>
    /// Over the real file system and the shipped
    /// connector: a ten-megabyte file of a type no format reads, held
    /// exclusively, is listed and stored with the one warning that says so,
    /// and nothing tried to read it.
    /// </summary>
    [Fact]
    public async Task ASourceWhoseTypeHasNoFormat_HeldExclusively_IsListedAndNeverOpened_OnTheRealFileSystem()
    {
        var path = Path.Combine(_handbook.Root, "blobs", "big.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[10 * 1024 * 1024]);
        using var tools = new TestTools(_handbook.Config with { IncludeGlobs = new[] { "**/*" } }, () => TestCorpus.FixedNow);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        tools.Store.Scalar<string>("SELECT failure FROM sources WHERE id = 'blobs/big.bin'").Should().BeNull("nothing tried to read it");
        SourceWarningsJson.Parse(tools.Store.Scalar<string>("SELECT warnings FROM sources WHERE id = 'blobs/big.bin'"))
            .Should().Equal("blobs/big.bin: unsupported content type application/octet-stream (no format registered)");
        tools.LastSyncReport!.ListingWarnings.Should().BeEmpty();
        tools.LastSyncReport.SourcesFailed.Should().Be(0);
    }
}
