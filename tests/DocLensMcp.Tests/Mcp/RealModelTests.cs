using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// What an agent sees of doclens as a user runs it: the server's own process over stdio, every setting at its default, and
// the default embedding model loaded by llama.cpp. The corpus is the handbook example, whose memo lets a contractor use
// staging with a sponsor's approval. Every other test runs stand-in models or none.
public sealed class RealModelTests : IDisposable
{
    /// <summary>How long the model may take to load and embed a handful of pieces, on the slowest machine that runs this.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromMinutes(2);

    private const string Memo = "memos/2026-03-contractor-staging.md";

    /// <summary>A question the memo answers and shares no word with but "an" and "the".</summary>
    private const string OtherWords = "who signs off when an outside worker needs the test environment";

    private readonly TestCorpus _corpus = TestCorpus.CopyExample("handbook");

    public void Dispose() => _corpus.Dispose();

    /// <summary>
    /// The server as a client starts it, with the model folder and <paramref name="setting"/>, if any, the only settings
    /// besides the corpus and the data directory: any other this machine sets is taken away.
    /// </summary>
    private ServerProcess Start((string Name, string Value)? setting = null)
    {
        var environment = EnvironmentConfig.Names.ToDictionary(name => name, _ => (string?)null, StringComparer.Ordinal);
        environment["DOCLENS_CORPUS_PATH"] = _corpus.Root;
        environment["DOCLENS_DATA_DIR"] = _corpus.DataDir;
        environment["DOCLENS_MODEL_DIR"] = ModelFactAttribute.ModelDir;
        if (setting is var (name, value))
            environment[name] = value;
        return new ServerProcess(_corpus.Root, _corpus.DataDir, environment);
    }

    private static async Task<JToken> DataAsync(ServerProcess server, string tool, JObject arguments)
    {
        var answer = await server.CallAsync(tool, arguments);
        answer["success"]!.Value<bool>().Should().BeTrue($"{tool} must succeed; got {answer}");
        return answer["data"]!;
    }

    /// <summary>health_check's data once no piece waits for a vector, asked again until then.</summary>
    private static async Task<JToken> EmbeddedAsync(ServerProcess server)
    {
        using var bounded = new CancellationTokenSource(_patience);
        while (true)
        {
            var health = await DataAsync(server, "health_check", new JObject());
            health["vectors"]!["problem"]!.Type.Should().Be(JTokenType.Null, $"the model must run; got {health["vectors"]}");
            if (health["vectors"]!["waiting"]!.Value<int>() == 0)
                return health;
            await Task.Delay(TimeSpan.FromMilliseconds(200), bounded.Token);
        }
    }

    /// <summary>The documents of a search's passages, in rank order.</summary>
    private static async Task<List<string>> DocumentsAsync(ServerProcess server, string query) =>
        (await DataAsync(server, "search", new JObject { ["query"] = query }))["passages"]!
            .Select(p => p["key"]!.Value<string>()!.Split('#')[0]).ToList();

    /// <summary>The model finds the memo by what it says; the same question by words alone does not.</summary>
    [ModelFact]
    public async Task AQuestionInOtherWords_FindsThePassageByMeaning()
    {
        using (var words = Start(("DOCLENS_EMBEDDINGS", "off")))
        {
            (await DocumentsAsync(words, OtherWords)).Should().NotContain(Memo, "it holds none of the question's words");
            await words.CloseAsync();
        }

        using var server = Start();
        await EmbeddedAsync(server);

        (await DocumentsAsync(server, OtherWords)).Should().Contain(Memo);
        await server.CloseAsync();
    }

    /// <summary>Every piece gets its vector in the background, health_check counts them, and search stops saying any waits.</summary>
    [ModelFact]
    public async Task TheVectorsFinish_AndHealthCheckAndSearchSaySo()
    {
        using var server = Start();

        var health = await EmbeddedAsync(server);

        health["models"]!["embedding"]!["model"]!.Value<string>().Should().Be("bge-small-en-v1.5");
        health["models"]!["embedding"]!["state"]!.Value<string>().Should().Be("loaded");
        health["vectors"]!["profile"]!.Value<string>().Should().Be("bge-small-en-v1.5");
        health["vectors"]!["embedded"]!.Value<int>().Should().BeGreaterThan(0)
            .And.BeLessThanOrEqualTo(health["corpus"]!["counts"]!["units"]!.Value<int>(), "a heading with no text has nothing to embed");
        var search = await server.CallAsync("search", new JObject { ["query"] = OtherWords });
        search["meta"]!["reasons"]!.Values<string>().Should().Equal("search results are ranked, not exhaustive");
        await server.CloseAsync();
    }

    /// <summary>A server started again on the same data directory takes every vector from there: its log announces none to make.</summary>
    [ModelFact]
    public async Task ASecondStart_EmbedsNothingAgain()
    {
        const string embeds = "wait for vectors; they are made in the background";
        int made;
        using (var first = Start())
        {
            made = (await EmbeddedAsync(first))["vectors"]!["embedded"]!.Value<int>();
            (await first.CloseAsync()).Should().Contain(embeds);
        }

        using var second = Start();
        var health = await DataAsync(second, "health_check", new JObject());

        health["vectors"]!["embedded"]!.Value<int>().Should().Be(made);
        health["vectors"]!["waiting"]!.Value<int>().Should().Be(0);
        (await second.CloseAsync()).Should().NotContain(embeds);
    }

    /// <summary>A paragraph added while the server runs is found by meaning once it has its vector, with nothing loaded again.</summary>
    [ModelFact]
    public async Task AnEdit_IsFoundByMeaning()
    {
        const string question = "where can I leave my bicycle";
        using var server = Start();
        await EmbeddedAsync(server);

        _corpus.WriteSource("policies/commuting.md", "# Commuting\n\nStaff who cycle to work lock up in the basement cage.\n");
        // The search reads the new file and queues its piece.
        await DocumentsAsync(server, question);
        await EmbeddedAsync(server);

        (await DocumentsAsync(server, question)).Should().StartWith("policies/commuting.md");
        await server.CloseAsync();
    }

    /// <summary>
    /// A question about nothing in the corpus: the vector list still ranks every piece, so the answer says that no
    /// document holds any of the question's words.
    /// </summary>
    [ModelFact]
    public async Task AQuestionAboutNothingInTheCorpus_IsAnsweredWithANote()
    {
        using var server = Start();
        await EmbeddedAsync(server);

        var found = await DataAsync(server, "search", new JObject { ["query"] = "volcanic eruptions near Reykjavik" });

        found["passages"]!.Should().NotBeEmpty().And.OnlyContain(p => p["found"]!.Single().Value<string>() == "meaning");
        found["notes"]!.Values<string>().Should().ContainSingle(n => n!.StartsWith("nothing in the corpus holds any", StringComparison.Ordinal));
        await server.CloseAsync();
    }
}
