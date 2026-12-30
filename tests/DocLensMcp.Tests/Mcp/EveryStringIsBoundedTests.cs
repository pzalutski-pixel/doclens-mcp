using System.Text;
using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// Every string an answer carries is bounded, proven for every argument rather than for the ones
// somebody thought of: unbounded, a 100 KB argument, heading or title would come back in an answer of
// over 100 KB. The cases are generated from the published tool schemas: every argument of every tool
// (a string as itself, any other as the wrong type) is sent as 100 KB, over a corpus whose documents
// carry 100 KB headings, titles and front matter fields.
public sealed class EveryStringIsBoundedTests : IDisposable
{
    /// <summary>
    /// The most any answer here may be. The corpus is the handbook and a few
    /// flooding documents, so every answer at the default limit is a few
    /// kilobytes; each 100 KB value it quotes is 200 characters and "…".
    /// </summary>
    public const int Bound = 24 * 1024;

    private static readonly string _huge = "#" + new string('x', 100_000) + "#";

    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");
    private readonly TestTools _tools;
    private readonly McpHarness _mcp;

    public EveryStringIsBoundedTests()
    {
        Flood(_handbook);
        _tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        _mcp = new McpHarness(Composition.ServerForTests(_handbook.Config, tools: _tools.ToolSet,
            toolCallTimeout: TimeSpan.FromSeconds(120), log: NullLog.Instance));
    }

    public void Dispose()
    {
        _tools.Dispose();
        _handbook.Dispose();
    }

    /// <summary>A heading, a title, a front matter and an HTML title, each quoting 100 KB, and a heading path six 200-character headings deep.</summary>
    private static void Flood(TestCorpus corpus)
    {
        var h = new string('h', 100_000);
        corpus.WriteSource("flood/heading.md", $"# {h}\n\nThe needle body.\n\n## {h}\n\nMore needle text {new string('t', 100_000)}.\n");
        corpus.WriteSource("flood/front.md", $"---\ntitle: {new string('f', 100_000)}\nstatus: {new string('s', 100_000)}\nowner: {h}\n"
            + $"applies_to: {new string('g', 100_000)}\n---\n# Front\n\nBody.\n");
        corpus.WriteSource("flood/page.html", $"<html><head><title>{h}</title></head><body><h1>{h}</h1><p>Page.</p></body></html>");
        // The longest heading path a document may have: six headings of 200 characters, one under the other.
        var deep = string.Concat(Enumerable.Range(1, 6).Select(level => $"{new string('#', level)} {new string((char)('0' + level), 200)}\n\nLevel {level} needle.\n\n"));
        corpus.WriteSource("flood/names.md", deep);
    }

    /// <summary>What each tool is called with before one of its strings is made 100 KB: every form, so each path a string can reach is taken.</summary>
    private Dictionary<string, JObject[]> Bases() => new()
    {
        ["map"] = [new JObject(), Obj("{'detail':'headings','path':'flood'}"), Obj("{'path':'flood/front.md'}")],
        ["search"] = [Obj("{'query':'needle'}")],
        ["load_corpus"] = [new JObject { ["corpusPath"] = _handbook.Root }],
        ["get"] = [Obj("{'key':'README.md'}"), Obj("{'key':'flood/heading.md'}")],
        ["health_check"] = [new JObject()]
    };

    private static JObject Obj(string singleQuoted) => TestCorpus.ParseJson(TestCorpus.Compact(singleQuoted));

    /// <summary>Every published tool and the names of its arguments, and which are lists, read from the tools/list golden.</summary>
    private static IEnumerable<(string Tool, List<(string Name, bool Array)> Strings)> PublishedStrings()
    {
        var golden = TestCorpus.ParseJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Mcp", "ToolsListGolden.json")));
        foreach (var tool in golden["result"]!["tools"]!)
        {
            var properties = (JObject?)tool["inputSchema"]!["properties"] ?? new JObject();
            // Every argument: a string or a list of them as itself, and any other as the
            // wrong type, whose refusal may quote what it was sent.
            var strings = properties.Properties()
                .Select(p => (p.Name, p.Value["type"]!.Value<string>() == "array")).ToList();
            yield return (tool["name"]!.Value<string>()!, strings);
        }
    }

    private IEnumerable<(string Case, string Tool, JObject Arguments)> Cases()
    {
        var bases = Bases();
        foreach (var (tool, strings) in PublishedStrings())
        {
            bases.Should().ContainKey(tool, "every published tool is called");
            foreach (var (b, n) in bases[tool].Select((b, n) => (b, n)))
            {
                yield return ($"{tool}#{n}", tool, b);
                foreach (var (name, array) in strings)
                {
                    var arguments = (JObject)b.DeepClone();
                    arguments[name] = array ? new JArray(_huge) : _huge;
                    yield return ($"{tool}#{n}.{name}", tool, arguments);
                }
            }
        }
    }

    [Fact]
    public async Task EveryAnswer_ToEveryArgumentOfEveryTool_StaysUnderTheBound()
    {
        (await _mcp.CallAsync("load_corpus", new JObject { ["corpusPath"] = _handbook.Root })).Length.Should().BeLessThan(Bound);

        var sizes = new List<string>();
        var over = new List<string>();
        foreach (var (name, tool, arguments) in Cases().ToList())
        {
            var answer = await _mcp.CallAsync(tool, arguments);
            var bytes = Encoding.UTF8.GetByteCount(answer);
            sizes.Add($"{name}: {bytes}");
            if (bytes > Bound)
                over.Add($"{name}: {bytes} bytes: {answer[..Math.Min(answer.Length, 160)]}");
        }

        sizes.Count.Should().BeGreaterThanOrEqualTo(21, "every argument of every tool, from each form it is called in, is a case");
        string.Join(Environment.NewLine, over).Should().BeEmpty($"no answer may be longer than {Bound} bytes, whatever it is asked with or quotes");
    }

    /// <summary>A 100 KB value in every string of the corpus: every tool, asked plainly, answers under the bound.</summary>
    [Fact]
    public async Task EveryTool_OverACorpusQuoting100KbEverywhere_StaysUnderTheBound()
    {
        (await _mcp.CallAsync("load_corpus", new JObject { ["corpusPath"] = _handbook.Root })).Length.Should().BeLessThan(Bound);
        var health = await _mcp.CallAsync("health_check", new JObject());
        Encoding.UTF8.GetByteCount(health).Should().BeLessThan(Bound, "health_check quotes the corpus path and the last sync, each cut");

        foreach (var arguments in new[] { "{'detail':'documents'}", "{'path':'flood/front.md'}", "{'path':'flood/names.md'}" })
        {
            var map = await _mcp.CallAsync("map", Obj(arguments));
            Encoding.UTF8.GetByteCount(map).Should().BeLessThan(Bound, $"a title and a front matter field are cut too: map {arguments}");
        }
    }

    /// <summary>The envelope a tool answers with, read out of the JSON-RPC response a client reads.</summary>
    private async Task<JObject> ToolAsync(string tool, JObject arguments)
    {
        var response = TestCorpus.ParseJson(await _mcp.CallAsync(tool, arguments));
        return TestCorpus.ParseJson(response["result"]!["content"]![0]!["text"]!.Value<string>()!);
    }

    /// <summary>
    /// Every identifier an answer returns names, when passed back, what it named: each document's source
    /// and each heading path map lists, and each section a search hit names, to get. The corpus has a
    /// heading path six 200-character headings deep, which is never answered cut to 200 characters and
    /// "…", since that names nothing.
    /// </summary>
    [Fact]
    public async Task EveryIdentifierAnAnswerReturns_NamesWhatItNamed_WhenPassedBack()
    {
        (await ToolAsync("load_corpus", new JObject { ["corpusPath"] = _handbook.Root }))["success"]!.Value<bool>().Should().BeTrue();
        var failures = new List<string>();
        var passedBack = 0;

        async Task Key(string key)
        {
            passedBack++;
            var answer = await ToolAsync("get", new JObject { ["key"] = key });
            if (!answer["success"]!.Value<bool>())
                failures.Add($"key '{key[..Math.Min(40, key.Length)]}…' ({key.Length}): {answer.ToString()[..Math.Min(300, answer.ToString().Length)]}");
        }

        // Every page of the headings, so each document and heading they list is passed back.
        var documents = new List<JToken>();
        for (var arguments = Obj("{'detail':'headings'}"); ;)
        {
            var outline = await ToolAsync("map", arguments);
            documents.AddRange(outline["data"]!["documents"]!);
            if (outline["meta"]!["nextCursor"]!.Type == JTokenType.Null)
                break;
            arguments = new JObject { ["detail"] = "headings", ["cursor"] = outline["meta"]!["nextCursor"] };
        }
        foreach (var document in documents)
        {
            var source = document["source"]!.Value<string>()!;
            await Key(source);
            foreach (var heading in document["headings"]!.Select(h => h["heading"]!.Value<string>()))
                await Key(source + "#" + heading);
        }
        // A hit's key is the key of its piece, heading path and all.
        var page = (await ToolAsync("search", Obj("{'query':'needle','limit':50}")))["data"]!;
        var hits = page["passages"]!.Concat(page["pointers"]!).ToList();
        foreach (var unit in hits)
            await Key(unit["key"]!.Value<string>()!);

        documents.SelectMany(d => d["headings"]!.Select(h => h["heading"]!.Value<string>())).Should()
            .Contain(h => h!.Length > 1_200, "six headings of 200 characters");
        hits.Select(u => u["key"]!.Value<string>()).Should().Contain(s => s!.Length > 1_200, "a hit in the deepest section names it whole");
        passedBack.Should().BeGreaterThan(20);
        failures.Should().BeEmpty();
    }

    /// <summary>A cut never splits a surrogate pair: 199 characters and an emoji is 199 characters and "…", or the emoji whole.</summary>
    [Fact]
    public void QuotedText_NeverSplitsASurrogatePair()
    {
        var text = new string('a', 199) + "\U0001F600" + "tail";

        var quoted = QuotedText.Of(text);

        quoted.Should().Be(new string('a', 199) + "…");
        char.IsHighSurrogate(quoted[^2]).Should().BeFalse();
        QuotedText.Of(new string('a', 198) + "\U0001F600" + "tail").Should().Be(new string('a', 198) + "\U0001F600" + "…");
    }

    /// <summary>The server over the wire, answering with the whole response line a client reads.</summary>
    private sealed class McpHarness(McpServer server)
    {
        private long _id;

        public async Task<string> CallAsync(string tool, JObject arguments)
        {
            var request = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = Interlocked.Increment(ref _id),
                ["method"] = "tools/call",
                ["params"] = new JObject { ["name"] = tool, ["arguments"] = arguments }
            };
            var response = await server.HandleRequestAsync(request.ToString(Newtonsoft.Json.Formatting.None));
            return JsonSerializer.Serialize(response, Json.WireOptions);
        }
    }
}
