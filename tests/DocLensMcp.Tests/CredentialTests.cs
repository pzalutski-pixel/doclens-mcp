using System.Text;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// No credential a user wrote into a URL reaches an answer or the index: a corpus URL loses its
// userinfo and every secret-named query value before it is stored or shown. Every string made from
// the configuration or a corpus path passes the log's redaction where it is made, and a document's
// own words are answered exactly as it says them. The first two cases serialise every answer they
// get, and the second reads every file the data directory holds.
public sealed class CredentialTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>The whole wire form of an answer, every field of it, as the server writes it.</summary>
    private static string Wire(ToolResult envelope) => System.Text.Json.JsonSerializer.Serialize(envelope, Json.WireOptions);

    /// <summary>Every byte every file in the data directory holds, the index and its write-ahead log included.</summary>
    private string DataDirectoryBytes() => string.Concat(Directory.GetFiles(_handbook.DataDir, "*", SearchOption.AllDirectories)
        .Select(f => Encoding.Latin1.GetString(File.ReadAllBytes(f))));

    /// <summary>
    /// DOCLENS_CORPUS_PATH with a token in its userinfo, a URL no connector reads, so the startup load
    /// fails: the failure is every answer's reason, and it quotes the URL without the token.
    /// </summary>
    [Fact]
    public async Task ATokenInTheCorpusUrl_IsInNoAnswer_WhenTheStartupLoadFails()
    {
        var config = _handbook.Config with { CorpusPath = "http://me%40x.com:SITESECRET@docs.example.com/docs/handbook" };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);

        var problem = await tools.ToolSet.AutoLoadAsync(CancellationToken.None);

        problem.Should().Be("No connector reads http://docs.example.com/docs/handbook. A corpus is a directory.");
        var health = await tools.GetHealthCheckAsync(CancellationToken.None);
        TestCorpus.Meta(health)["reasons"]!.Values<string>().Should().Contain($"auto-load failed: {problem}");
        Wire(health).Should().NotContain("SITESECRET").And.NotContain("me%40x.com");
        var server = Composition.ServerForTests(config, tools: tools.ToolSet, toolCallTimeout: TimeSpan.FromSeconds(30));
        var map = await new Mcp.McpHarnessOps(server).CallToolAsync("map");
        map.ToString(Newtonsoft.Json.Formatting.None).Should().NotContain("SITESECRET").And.NotContain("me%40x.com");
    }

    /// <summary>
    /// The https form, which loads (the site is the test's connector): the corpus path every answer
    /// shows and the index stores is the URL without its userinfo and without a secret-named query
    /// value, and the ordinary query parameter the URL carries stays.
    /// </summary>
    [Fact]
    public async Task ATokenInTheCorpusUrl_IsInNoAnswerAndNotInTheIndex_WhenTheCorpusLoads()
    {
        const string url = "https://me%40x.com:SITESECRET@docs.example.com/docs/handbook?token=QUERYSECRET&q=topic%3Dleave";
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, _ => new FakeConnector(_handbook.Root));

        var load = await tools.LoadCorpusAsync(url, null, CancellationToken.None);
        var answers = new[] { load, await tools.GetHealthCheckAsync(CancellationToken.None), await tools.MapAsync(CancellationToken.None) };

        TestCorpus.Data(load)["corpusPath"]!.Value<string>().Should().Be("https://docs.example.com/docs/handbook?q=topic%3Dleave");
        TestCorpus.Data(answers[1])["corpus"]!["corpusPath"]!.Value<string>().Should().Be("https://docs.example.com/docs/handbook?q=topic%3Dleave");
        TestCorpus.Data(answers[2])["corpus"]!["path"]!.Value<string>().Should().Be("https://docs.example.com/docs/handbook?q=topic%3Dleave");
        foreach (var answer in answers)
            Wire(answer).Should().NotContain("SITESECRET").And.NotContain("QUERYSECRET").And.NotContain("me%40x.com");
        tools.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        DataDirectoryBytes().Should().NotContain("SITESECRET").And.NotContain("QUERYSECRET").And.NotContain("me%40x.com")
            .And.Contain("docs.example.com/docs/handbook", "the index keeps the corpus path, without its credentials");
    }

    /// <summary>
    /// A document's own words are answered exactly as it says them, a URL with userinfo and a
    /// secret-named query value in a runbook included: the section's text in get and search's
    /// passage of it.
    /// </summary>
    [Fact]
    public async Task ADocumentsOwnUrl_IsAnsweredExactlyAsTheDocumentSaysIt()
    {
        const string Said = "Call https://user:pass@example.com/api?api_key=DOCVALUE to rotate.";
        _handbook.WriteSource("runbooks/rotation.md", "# Key rotation\n\n" + Said + "\n");
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        var searched = TestCorpus.Data(await tools.SearchAsync("rotate", null, null, CancellationToken.None));
        var got = TestCorpus.Data(await tools.GetAsync("runbooks/rotation.md#Key rotation", null, CancellationToken.None));

        searched["passages"]!.Single()["text"]!.Value<string>().Should().Be(Said);
        got["text"]!.Value<string>().Should().Be(Said);
    }

    /// <summary>
    /// A string made from a configured value quotes a URL in it without its credential, where the
    /// string is made: a corpus path in a scheme doclens has no connector for, refused to load_corpus
    /// and at start from DOCLENS_CORPUS_PATH, and a setting's warning.
    /// </summary>
    [Fact]
    public async Task ACorpusPathOrASettingWithACredential_IsQuotedWithoutIt()
    {
        const string Path = "ftp://u:PASSWORD2@h/x?api_key=KEY1&keys=handbook";
        const string Quoted = "not a 'ftp' URL: ftp://***@h/x?api_key=***&keys=handbook.";
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        var config = _handbook.Config with { CorpusPath = Path };
        using var started = new TestTools(config, () => TestCorpus.FixedNow);

        var refused = TestCorpus.ErrorOf(await tools.LoadCorpusAsync(Path, null, CancellationToken.None), "INVALID_PARAMETER");
        var problem = await started.ToolSet.AutoLoadAsync(CancellationToken.None);
        var warnings = DocLensConfig.Read(name => name == "DOCLENS_INCLUDE" ? "https://me:CFGSECRET@h/x," : null).ConfigWarnings;

        refused["message"]!.Value<string>().Should().Contain(Quoted).And.NotContain("PASSWORD2").And.NotContain("KEY1");
        problem.Should().Contain(Quoted).And.NotContain("PASSWORD2").And.NotContain("KEY1");
        Wire(await started.GetHealthCheckAsync(CancellationToken.None)).Should().Contain(Quoted).And.NotContain("PASSWORD2");
        warnings.Should().ContainSingle().Which.Should().Be("DOCLENS_INCLUDE='https://***@h/x,' has an empty entry; it was ignored");
    }

    /// <summary>
    /// A credential written into a corpus URL changes nothing of which corpus
    /// it names: the userinfo and the secret parameters are cut out of the URL
    /// as written, and the rest of it is kept to the character. Rebuilding the
    /// URL would escape the query's spaces and change a host's case or an escape
    /// in the path, giving the two spellings different corpus ids.
    /// </summary>
    [Theory]
    [InlineData("https://site.example.com/docs/handbook?q=topic = leave", "https://me:api-token@site.example.com/docs/handbook?q=topic = leave")]
    [InlineData("https://Site.Example.com/docs/handbook", "https://me:api-token@Site.Example.com/docs/handbook")]
    [InlineData("https://site.example.com/docs/%7Eme?q=a%3Db", "https://me%40x.com:api-token@site.example.com/docs/%7Eme?token=Q&q=a%3Db")]
    [InlineData("https://site.example.com/docs/handbook?q=owner = me@example.com&b=1#top",
        "https://me:api-token@site.example.com/docs/handbook?api_key=K&q=owner = me@example.com&Password=P&b=1#top")]
    [InlineData("https://site.example.com/docs/handbook", "https://site.example.com/docs/handbook?token=Q")]
    [InlineData("https://site.example.com:8443/docs/handbook?keys=handbook", "https://me:api-token@site.example.com:8443/docs/handbook?keys=handbook&secret=S")]
    public void ACredentialInACorpusUrl_ChangesNeitherTheUrlAsWrittenNorItsCorpusId(string bare, string withCredentials)
    {
        EndpointPolicy.WithoutCredentials(withCredentials).Should().Be(bare);
        EndpointPolicy.WithoutCredentials(bare).Should().Be(bare, "a URL without credentials comes back exactly as it came");
        DataDirectory.CorpusIdForRemote(EndpointPolicy.WithoutCredentials(withCredentials)).Should().Be(DataDirectory.CorpusIdForRemote(bare));
    }
}
