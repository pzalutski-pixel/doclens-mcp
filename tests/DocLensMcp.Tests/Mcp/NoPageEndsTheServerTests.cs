using System.Text;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// A page that nests the parser's calls deeply must not end the server. A stack overflow ends
// the process with no exception to catch, so these tests run a real server process.
public sealed class NoPageEndsTheServerTests
{
    /// <summary>
    /// The least forgiving conditions for a deep parse: every thread made at the default size gets
    /// 512 KiB, a third of the thread pool's on Windows, and the tiered-compilation settings are
    /// cleared, so the first calls run under the least optimizing JIT, whose frames are the largest.
    /// </summary>
    private static readonly Dictionary<string, string?> _smallStacksUnderTier0 = new()
    {
        ["DOTNET_Thread_DefaultStackSize"] = "80000",
        ["DOTNET_TieredCompilation"] = null,
        ["COMPlus_TieredCompilation"] = null,
    };

    private static string Repeat(string unit, int count) => new StringBuilder(unit.Length * count).Insert(0, unit, count).ToString();

    private const string AsParagraphs = "it is read as paragraphs, with no headings and no code blocks";

    /// <summary>
    /// Writes two pages that nest the HTML parser's calls deeply beside the corpus's own documents:
    /// ten thousand &lt;/&gt; in a row, each read by three nested calls, and three hundred
    /// &lt;pre&gt;&lt;/&gt; in a table.
    /// </summary>
    private static void WriteDeeplyNestingPages(TestCorpus corpus)
    {
        corpus.WriteSource("pages/run.html", "<h1>Top</h1>" + Repeat("</>", 10_000) + "<h2>Next</h2>");
        corpus.WriteSource("pages/table.html", "<h1>Top</h1><table>" + Repeat("<pre></>", 300) + "x");
    }

    /// <summary>
    /// A server started on a corpus holding these pages answers initialize and map, each page read
    /// as paragraphs with the warning that says why, and the same pages loaded from another folder by
    /// load_corpus leave it answering too.
    /// </summary>
    [Fact]
    public async Task DeeplyNestingPages_AtStartupAndByLoadCorpus_LeaveTheServerAnswering_EachPageReadAsParagraphsWithAWarning()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        using var second = TestCorpus.CopyExample("handbook");
        WriteDeeplyNestingPages(corpus);
        WriteDeeplyNestingPages(second);
        using var server = new ServerProcess(corpus.Root, corpus.DataDir, _smallStacksUnderTier0);

        var initialize = await server.RequestAsync("initialize", TestCorpus.ParseJson(
            """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"no-page-ends-it","version":"1"}}"""));
        initialize["result"].Should().NotBeNull("the server answers initialize");

        var map = await server.CallAsync("map", new JObject());
        map["success"]!.Value<bool>().Should().BeTrue($"map answers; got {map}");
        var documents = map["data"]!["documents"]!.ToDictionary(d => d["source"]!.Value<string>()!);
        documents.Keys.Should().Contain("policies/access.md", "the corpus's own documents are read");
        documents["pages/run.html"]["headings"]!.Values<string>().Should().BeEmpty();
        documents["pages/run.html"]["warnings"]!.Values<string>().Should().Equal($"the document has a run of more than 128 </> in a row; {AsParagraphs}");
        documents["pages/table.html"]["headings"]!.Values<string>().Should().BeEmpty();
        documents["pages/table.html"]["warnings"]!.Values<string>().Should().Equal(
            $"the document opens more than 16 pre or listing elements in a row; {AsParagraphs}");

        var load = await server.CallAsync("load_corpus", new JObject { ["corpusPath"] = second.Root });
        load["success"]!.Value<bool>().Should().BeTrue($"load_corpus answers; got {load}");
        (await server.CallAsync("health_check", new JObject()))["success"]!.Value<bool>().Should().BeTrue("the server is still answering");
        await server.CloseAsync();
    }
}
