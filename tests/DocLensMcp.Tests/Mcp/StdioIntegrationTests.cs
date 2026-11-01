using System.Diagnostics;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// The out-of-process spine: spawns the actual server binary and drives real JSON-RPC over
// stdin/stdout the way an MCP client does. It covers what no in-process test can: wire
// serialization, stdout purity (every stdout line is a JSON-RPC message; logs go to stderr),
// DOCLENS_CORPUS_PATH auto-load, DOCLENS_DATA_DIR placement, both protocol eras on one pipe, and
// clean EOF shutdown.
public class StdioIntegrationTests
{
    [Fact]
    public async Task RealServerOverStdio_FullSessionContract()
    {
        using var corpus = TestCorpus.Copy();
        var repoRoot = FindRepoRoot();
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
        var serverDll = Path.Combine(repoRoot, "src", "bin", configuration, "net10.0", "doclens.dll");
        File.Exists(serverDll).Should().BeTrue($"the server must be built in {configuration} before this test runs (building the tests builds src)");

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            ArgumentList = { serverDll },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = repoRoot,
            // The wire is UTF-8 regardless of the console code page (437 on a stock Windows).
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
            StandardOutputEncoding = new System.Text.UTF8Encoding(false),
            StandardErrorEncoding = new System.Text.UTF8Encoding(false)
        };
        psi.Environment["DOCLENS_CORPUS_PATH"] = corpus.Root;
        psi.Environment["DOCLENS_DATA_DIR"] = corpus.DataDir;
        psi.Environment["DOCLENS_LOG_LEVEL"] = "Debug"; // exercise the stderr channel under load

        using var process = Process.Start(psi)!;
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            // 1. Legacy initialize: version negotiation, identity, instructions.
            var init = await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"stdio-test","version":"1"}}}""");
            init["result"]!["protocolVersion"]!.Value<string>().Should().Be("2025-06-18", "a supported client version is echoed");
            init["result"]!["serverInfo"]!["name"]!.Value<string>().Should().Be("doclens");
            init["result"]!["serverInfo"]!["version"]!.Value<string>().Should().Be(typeof(McpServer).Assembly.GetName().Version!.ToString(3),
                "the spawned binary must be the build this suite was compiled against");
            init["result"]!["instructions"]!.Value<string>().Should().Contain("Sync mode is strict");

            // A notification must produce no output line at all; the next request's reply must be the very next line.
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await process.StandardInput.FlushAsync();

            // 2. tools/list golden over the REAL pipe.
            var list = await RoundTripAsync(process, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            list["id"]!.Value<long>().Should().Be(2, "the notification produced no line, so this line answers request 2");
            var goldenPath = Path.Combine(AppContext.BaseDirectory, "Mcp", "ToolsListGolden.json");
            var golden = TestCorpus.ParseJson(File.ReadAllText(goldenPath).Trim());
            JToken.DeepEquals(list["result"]!["tools"], golden["result"]!["tools"]).Should().BeTrue(
                "the tools/list response over stdio must match the golden snapshot exactly");

            // 3. A tool call waits for the startup load from DOCLENS_CORPUS_PATH, so health_check finds the corpus loaded.
            var health = ParseInner(await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"health_check","arguments":{}}}"""));
            health["success"]!.Value<bool>().Should().BeTrue($"health_check must succeed; got {health}");
            health["data"]!["corpus"]!["loaded"]!.Value<bool>().Should().BeTrue("DOCLENS_CORPUS_PATH auto-loads at startup");
            health["data"]!["corpus"]!["counts"]!["sources"]!.Value<int>().Should().Be(4);
            health["data"]!["corpus"]!["counts"]!["units"]!.Value<int>().Should().Be(10);
            var indexFile = health["data"]!["corpus"]!["indexFile"]!.Value<string>()!;
            indexFile.Should().StartWith(corpus.DataDir.Replace('\\', '/'), "the index lives in DOCLENS_DATA_DIR, never in the corpus");
            File.Exists(indexFile).Should().BeTrue();

            // 4. One ranked tool over the wire: search finds the section, and says it is ranked.
            var found = ParseInner(await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"search","arguments":{"query":"heartbeats"}}}"""));
            found["success"]!.Value<bool>().Should().BeTrue($"search must succeed; got {found}");
            found["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
            found["data"]!["passages"]!.Select(u => u["key"]!.Value<string>()).Should().Equal("docs/workers.md#Workers / Heartbeats@1");

            // 5. One value-pinned exact tool: get with a complete answer.
            var section = ParseInner(await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get","arguments":{"key":"docs/workers.md#Workers / Heartbeats"}}}"""));
            section["success"]!.Value<bool>().Should().BeTrue($"get must succeed; got {section}");
            section["meta"]!["completeness"]!.Value<string>().Should().Be("complete");
            section["data"]!["text"]!.Value<string>().Should().Be("A worker that misses three heartbeats is marked offline.");

            // 6. The sync contract over the real process: delete a file on disk, no reload, the next answer reflects it.
            corpus.DeleteSource("docs/workers.md");
            var after = ParseInner(await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"search","arguments":{"query":"heartbeats"}}}"""));
            after["meta"]!["totalCount"]!.Value<int>().Should().Be(0, "the deleted file's sections were removed by query-time sync");

            // 7. An in-band error over the pipe.
            var missing = await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"get","arguments":{"key":"docs/nope.md"}}}""");
            missing["result"]!["isError"]!.Value<bool>().Should().BeTrue();
            ParseInner(missing)["error"]!["code"]!.Value<string>().Should().Be("SOURCE_NOT_FOUND");

            // 7b. Non-ASCII survives both directions of the pipe (Windows code page 437 would turn "…" into ".").
            corpus.WriteSource("notes/cafe.md", "# Café\n\nA naïve résumé … done.\n");
            var accented = ParseInner(await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":80,"method":"tools/call","params":{"name":"search","arguments":{"query":"naïve"}}}"""));
            accented["success"]!.Value<bool>().Should().BeTrue($"search must succeed; got {accented}");
            accented["data"]!["passages"]!.Single()["text"]!.Value<string>()
                .Should().Be("A naïve résumé … done.", "UTF-8 must round-trip byte-exactly through stdin and stdout");

            // 8. Modern era on the same pipe: discover, then a modern call.
            var discover = await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":"d-1","method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}""");
            discover["id"]!.Value<string>().Should().Be("d-1", "string ids round-trip");
            discover["result"]!["resultType"]!.Value<string>().Should().Be("complete");
            discover["result"]!["supportedVersions"]!.Values<string>().First().Should().Be("2026-07-28");
            var modernCall = await RoundTripAsync(process,
                """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"map","arguments":{},"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}""");
            modernCall["result"]!["resultType"]!.Value<string>().Should().Be("complete");
            modernCall["result"]!["_meta"]!["io.modelcontextprotocol/serverInfo"]!["name"]!.Value<string>().Should().Be("doclens");
            ParseInner(modernCall)["data"]!["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal(
                new[] { "docs/history.md", "docs/scheduler.md", "notes/cafe.md", "notes/glossary.md" }, "workers.md went in step 6 and cafe.md came in step 7b");

            // 9. EOF on stdin → clean shutdown.
            process.StandardInput.Close();
            process.WaitForExit(30_000).Should().BeTrue("the server must shut down when stdin closes");
            process.ExitCode.Should().Be(0, "EOF shutdown is the normal exit path");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(TimeSpan.FromSeconds(30));
            }
            // What the server wrote is read within a bound too: a pipe something else still holds never ends.
            var stderr = await stderrTask.WaitAsync(TimeSpan.FromSeconds(30));
            stderr.Should().Contain("Auto-loading corpus", "logs go to stderr, not stdout");
        }
    }

    // Writes one request line and reads exactly one response line, asserting
    // stdout purity: the line must parse as a JSON-RPC envelope.
    private static async Task<JObject> RoundTripAsync(Process process, string requestJson)
    {
        await process.StandardInput.WriteLineAsync(requestJson);
        await process.StandardInput.FlushAsync();
        // The server must answer within the read timeout; a server that does not fails this test, not the run.
        var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));
        line.Should().NotBeNullOrEmpty("EOF or an empty stdout line means the server died or polluted stdout");
        JObject envelope;
        try
        { envelope = TestCorpus.ParseJson(line!); }
        catch (Exception ex) { throw new InvalidDataException($"stdout line is not JSON (stdout purity violated): {ex.Message}\nLine: {line}"); }
        envelope["jsonrpc"]!.Value<string>().Should().Be("2.0");
        return envelope;
    }

    private static JObject ParseInner(JObject envelope)
    {
        var text = envelope["result"]!["content"]![0]!["text"]!.Value<string>()!;
        return TestCorpus.ParseJson(text);
    }

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "DocLensMcp.slnx")))
            dir = Directory.GetParent(dir)?.FullName;
        return dir ?? throw new InvalidOperationException("Could not find DocLensMcp.slnx above the test output directory");
    }
}
