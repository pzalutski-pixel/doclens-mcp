using System.Reflection;
using System.Text;
using DocLensMcp.Ingestion.Text;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// The connector contract. A listing is one value — its items, what it refused, whether it is
// short, what was excluded — not state a connector keeps between calls, and the sync records
// it. A fetched document is bytes, a content type and the encoding the source
// declares; the format turns the bytes into text: a byte-order mark first, then the declared
// encoding, then UTF-8, with every unreadable sequence replaced and stated. A source whose type
// has no format is listed and stored with its warning, and never opened.
public sealed class ConnectorContractTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    // ---- a source no format reads is never read ----------------------------------

    /// <summary>
    /// A 10 MB binary matched by <c>DOCLENS_INCLUDE=**/*</c>, held open with no
    /// sharing for the whole load. It is listed and stored with the warning its
    /// type earns, and the connector is never asked for it: on Windows a fetch
    /// would fail on the lock, a source that could not be read, named in every
    /// answer.
    /// </summary>
    [Fact]
    public async Task ASourceWhoseTypeHasNoFormat_IsListedAndStored_AndNeverOpened()
    {
        var path = Path.Combine(_corpus.Root, "blobs", "big.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[10 * 1024 * 1024]);
        var config = _corpus.Config with { IncludeGlobs = new[] { "**/*" } };
        FakeConnector? connector = null;
        using var tools = new TestTools(config, () => TestCorpus.FixedNow,
            connectorFactory: root => connector = new FakeConnector(root, TestConnectors.Settings(include: new[] { "**/*" })));

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        connector!.Fetched.Should().NotContain("blobs/big.bin", "a type no format reads is never opened");
        tools.Store.Scalar<string>("SELECT failure FROM sources WHERE id = 'blobs/big.bin'").Should().BeNull(
            "nothing tried to read it, so nothing failed");
        SourceWarningsJson.Parse(tools.Store.Scalar<string>("SELECT warnings FROM sources WHERE id = 'blobs/big.bin'"))
            .Should().Equal("blobs/big.bin: unsupported content type application/octet-stream (no format registered)");
        tools.Store.Scalar<int>("SELECT count(*) FROM units WHERE source_id = 'blobs/big.bin'").Should().Be(0);
        var reasons = TestCorpus.Meta(await tools.MapAsync(CancellationToken.None))["reasons"]!.Values<string>();
        reasons.Should().Contain("corpus-wide: 1 source has an unsupported content type and holds no sections: blobs/big.bin")
            .And.NotContain(r => r!.Contains("could not be read", StringComparison.Ordinal));
    }

    // ---- the contract has no listing state --------------------------------------

    /// <summary>
    /// The interface is a name, a listing and a fetch; the connector keeps
    /// nothing of one listing for the next to read — the warnings, the
    /// short-listing flag and the exclusion count are the listing's own
    /// fields, not properties of the connector.
    /// </summary>
    [Fact]
    public void TheConnectorContract_IsAListingAndAFetch_WithNoListingStateOfItsOwn()
    {
        typeof(ISourceConnector).GetProperties().Select(p => p.Name).Should().BeEquivalentTo("Name");
        typeof(ISourceConnector).GetMethods().Where(m => !m.IsSpecialName).Select(m => m.Name)
            .Should().BeEquivalentTo("ListAsync", "FetchAsync");
        typeof(ISourceConnector).GetMethod("ListAsync")!.ReturnType.Should().Be<Task<SourceListing>>();
        foreach (var type in new[] { typeof(FileSystemConnector) })
        {
            type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Select(p => p.Name)
                .Where(n => n.Contains("Listing", StringComparison.Ordinal) || n.Contains("Excluded", StringComparison.Ordinal))
                .Should().BeEmpty($"{type.Name} keeps nothing of a listing");
        }
    }

    /// <summary>The listing says what it refused and what it excluded, and the sync report records both.</summary>
    [Fact]
    public async Task TheSync_RecordsWhatTheListingSaidAboutItself()
    {
        _corpus.WriteSource("vendor/lib.md", "# Lib\n\nExcluded.\n");
        var config = _corpus.Config with { ExcludeGlobs = new[] { "vendor/**" } };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);

        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        tools.LastSyncReport!.ExcludedEntries.Should().Be(1);
        tools.LastSyncReport.ListingWarnings.Should().BeEmpty("an exclusion the user asked for is not a warning");
        TestCorpus.Data(await tools.GetHealthCheckAsync(CancellationToken.None))["corpus"]!["excludedEntries"]!
            .Value<int>().Should().Be(1, "health_check reads it from where the sync recorded it");
    }

    // ---- the format decodes -----------------------------------------------------

    [Fact]
    public void AByteOrderMark_SaysTheEncoding_AndIsNotText()
    {
        var utf8 = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("# Café\n")).ToArray();
        var utf16 = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("# Café\n")).ToArray();

        DocumentText.Decode(utf8, declared: "iso-8859-1").Should().Be(new DecodedText("# Café\n", null),
            "a byte-order mark outranks what the source declared");
        DocumentText.Decode(utf16, declared: null).Should().Be(new DecodedText("# Café\n", null));
    }

    [Fact]
    public void ADeclaredEncoding_IsHonoured_AndOneThisBuildDoesNotKnow_IsReadAsUtf8AndSaidSo()
    {
        var latin1 = new byte[] { 0x63, 0x61, 0x66, 0xE9 }; // "café" in ISO-8859-1

        DocumentText.Decode(latin1, declared: "iso-8859-1").Should().Be(new DecodedText("café", null));
        DocumentText.Decode(Encoding.UTF8.GetBytes("plain"), declared: "x-no-such-charset").Should().Be(new DecodedText("plain",
            "declared encoding 'x-no-such-charset' is not one this build reads; read as UTF-8"));
    }

    [Fact]
    public void BytesTheEncodingCannotRead_AreReplacedAndCounted()
    {
        var bytes = Encoding.UTF8.GetBytes("ok ").Concat(new byte[] { 0xFF }).Concat(Encoding.UTF8.GetBytes(" and "))
            .Concat(new byte[] { 0xC3 }).ToArray();

        DocumentText.Decode(bytes, declared: null).Should().Be(new DecodedText("ok � and �",
            "2 byte sequences are not valid utf-8 and read as U+FFFD"));
    }

    /// <summary>
    /// A Markdown file with a byte that is not UTF-8 is still read, and the source states what
    /// was replaced as a format warning.
    /// </summary>
    [Fact]
    public async Task ADocumentWithBytesItsEncodingCannotRead_IsReadAndSaysSo()
    {
        var path = Path.Combine(_corpus.Root, "docs", "latin.md");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes("# Latin\n\nThe caf").Concat(new byte[] { 0xE9 })
            .Concat(Encoding.UTF8.GetBytes(" is open.\n")).ToArray());
        using var tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow);

        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        SourceWarningsJson.Parse(tools.Store.Scalar<string>("SELECT warnings FROM sources WHERE id = 'docs/latin.md'"))
            .Should().Equal("1 byte sequence is not valid utf-8 and read as U+FFFD");
        tools.Store.Scalar<string>("SELECT text FROM units WHERE source_id = 'docs/latin.md' AND heading_path = 'Latin'")
            .Should().Be("The caf� is open.");
    }

    // ---- what the registry knows ------------------------------------------------

    /// <summary>
    /// What a corpus path may be is a sentence composed from what each factory
    /// says it reads; the registry itself names no source system, and the
    /// sentence a user sees is the one the factories compose.
    /// </summary>
    [Fact]
    public void WhatACorpusPathMayBe_IsComposedFromTheFactories_AndTheRegistryNamesNoSourceSystem()
    {
        Composition.Connectors().WhatACorpusPathMayBe.Should().Be("A corpus is a directory.");
        new ConnectorRegistry(new IConnectorFactory[] { new FileSystemConnectorFactory(), new DescribedFactory("a test site") }).WhatACorpusPathMayBe
            .Should().Be("A corpus is a directory, or a test site.", "the sentence names what the factories registered read, and nothing else");
        SourceTree.Named("Ingestion/ConnectorRegistry.cs").Text.Should().NotContain("FileSystem", "the registry names no connector it holds");
    }

    /// <summary>A factory that only says what it reads.</summary>
    private sealed class DescribedFactory(string describes) : IConnectorFactory
    {
        public string Scheme => "test";

        public string Describes => describes;

        public bool CanHandle(SourceSpec spec) => false;

        public ISourceConnector Create(SourceSpec spec, ConnectorSettings settings) => throw new InvalidOperationException("never asked");
    }
}
