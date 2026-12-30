using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// doclens is an MCP server over stdio and every setting comes from the environment; besides no arguments
// at all, the only command lines it takes are `doclens eval`, `doclens models`, and `doclens --help` and
// `--version`, which say what it is. Anything else is refused before the server starts, with one usage line on stderr and exit code 2, so a command that does not exist
// never runs a server waiting on stdin instead. No test here lets `doclens models` reach the network: each
// runs it with nothing to download, or with DOCLENS_MODEL_DIR, which never downloads.
public sealed class CommandLineTests
{
    [Theory]
    [InlineData("check")]
    [InlineData("-help")]
    [InlineData("--version", "models")]
    [InlineData("evaluate")]
    [InlineData("model")]
    public async Task ACommandDoclensDoesNotHave_IsRefused_WithOneUsageLine_AndExitCode2(params string[] words)
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        using var server = new ServerProcess(corpus.Root, corpus.DataDir, arguments: words);

        var stderr = await server.ExitWithinAsync(ServerProcess.ExitPatience);

        server.ExitCode.Should().Be(2);
        stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Should().Equal(
            "usage: doclens (an MCP server over stdio, configured by DOCLENS_* environment variables) | "
            + "doclens eval <fixture-dir> [--corpus <folder>] [--baseline <file>] [--write-baseline <file>] "
            + "[--configurations <file>] [--only <name,...>] [--data <folder>] [--json] | "
            + "doclens models [--check]");
        Directory.EnumerateFileSystemEntries(corpus.DataDir).Should().BeEmpty("the refused command starts no server and opens no index");
    }

    /// <summary>Each spelling of help prints one page to stdout, naming every command and where the settings are documented, and succeeds.</summary>
    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public async Task Help_SaysWhatDoclensIs_ItsCommands_AndWhereItsSettingsAre(string spelling)
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        using var help = new ServerProcess(corpus.Root, corpus.DataDir, arguments: new[] { spelling });

        var output = await help.OutputAsync(ServerProcess.ExitPatience);
        var stderr = await help.ExitWithinAsync(ServerProcess.ExitPatience);

        help.ExitCode.Should().Be(0);
        stderr.Should().BeEmpty();
        output.Should().StartWith("doclens is an MCP server").And.EndWith($" at {Project("RepositoryUrl")}#configuration\n");
        output.Split('\n').Where(l => l.StartsWith("  doclens", StringComparison.Ordinal)).Select(l => l[2..].Split("  ")[0]).Should().Equal(
            "doclens", ModelsCommand.Usage, "doclens eval <fixture-dir>", "doclens --help | -h | help", "doclens --version");
        Options(output).Should().Equal(Options(EvalCommand.Usage + ModelsCommand.Usage).OrderBy(o => o == "[--check]" ? 0 : 1), "models comes first in the help");
        output.Split('\n').Should().OnlyContain(l => l.Length <= 115, "a line fits a terminal");
        Directory.EnumerateFileSystemEntries(corpus.DataDir).Should().BeEmpty("help starts no server and opens no index");
    }

    /// <summary>Each option a usage text gives in brackets, in order.</summary>
    private static List<string> Options(string usage) => Regex.Matches(usage, @"\[--[^\]]+\]").Select(m => m.Value).ToList();

    /// <summary>A property as the project file states it.</summary>
    private static string Project(string property) =>
        XDocument.Load(Path.Combine(TestCorpus.RepoRoot, "src", "DocLensMcp.csproj")).Descendants(property).Single().Value;

    /// <summary>The version alone, as the project file states it, so a script can read it.</summary>
    [Fact]
    public async Task Version_IsTheProjectsVersionAndNothingElse()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        using var version = new ServerProcess(corpus.Root, corpus.DataDir, arguments: new[] { "--version" });

        var output = await version.OutputAsync(ServerProcess.ExitPatience);
        var stderr = await version.ExitWithinAsync(ServerProcess.ExitPatience);

        version.ExitCode.Should().Be(0);
        stderr.Should().BeEmpty();
        output.Should().Be(Project("Version") + "\n");
        Directory.EnumerateFileSystemEntries(corpus.DataDir).Should().BeEmpty();
    }

    /// <summary>`doclens models` takes nothing but <c>--check</c>; anything else is its usage line and exit code 2.</summary>
    [Theory]
    [InlineData("--help")]
    [InlineData("--check", "--force")]
    public async Task Models_WithAnArgumentItDoesNotTake_IsRefused_WithItsUsageLine(params string[] words)
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        using var models = new ServerProcess(null, corpus.DataDir, _nothingLocal, new[] { "models" }.Concat(words).ToList());

        var stderr = await models.ExitWithinAsync(ServerProcess.ExitPatience);

        models.ExitCode.Should().Be(2);
        stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().Equal(
            $"doclens models: {string.Join(' ', words)} is not an argument it takes", "usage: doclens models [--check]");
        Directory.EnumerateFileSystemEntries(corpus.DataDir).Should().BeEmpty("a refused command fetches nothing");
    }

    /// <summary>With no local model configured there is nothing to fetch, and the command says so and succeeds.</summary>
    [Fact]
    public async Task Models_WithNoLocalModel_SaysSo_AndFetchesNothing()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        using var models = new ServerProcess(null, corpus.DataDir, _nothingLocal, new[] { "models", "--check" });

        var output = await models.OutputAsync(ServerProcess.ExitPatience);
        await models.ExitWithinAsync(ServerProcess.ExitPatience);

        models.ExitCode.Should().Be(0);
        output.Should().Be("no local model is configured: DOCLENS_EMBEDDINGS is not local and DOCLENS_RERANK is not local\n");
        Directory.EnumerateFileSystemEntries(corpus.DataDir).Should().BeEmpty();
    }

    /// <summary>
    /// With DOCLENS_MODEL_DIR set nothing is downloaded: a folder without the file is stated, and a file there that
    /// is not the profile's is refused and left where it is, since the folder is the user's.
    /// </summary>
    [Fact]
    public async Task Models_WithAModelDir_ChecksTheFilesThere_AndNeverDownloads()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        // Beside the data directory, inside the temporary folder the corpus deletes when disposed.
        var folder = Path.Combine(Path.GetDirectoryName(corpus.DataDir)!, "model-copies");
        Directory.CreateDirectory(folder);
        var environment = new Dictionary<string, string?> { ["DOCLENS_EMBEDDINGS"] = "local", ["DOCLENS_MODEL_DIR"] = folder };
        using (var empty = new ServerProcess(null, corpus.DataDir, environment, new[] { "models" }))
        {
            var stderr = await empty.ExitWithinAsync(ServerProcess.ExitPatience);
            empty.ExitCode.Should().Be(1);
            stderr.Should().Be("doclens models: bge-small-en-v1.5: DOCLENS_MODEL_DIR holds no bge-small-en-v1.5-f16.gguf; "
                + "doclens does not download while it is set\n");
        }

        var planted = Path.Combine(folder, "bge-small-en-v1.5-f16.gguf");
        File.WriteAllText(planted, "not a model");
        using (var wrong = new ServerProcess(null, corpus.DataDir, environment, new[] { "models" }))
        {
            var stderr = await wrong.ExitWithinAsync(ServerProcess.ExitPatience);
            wrong.ExitCode.Should().Be(1);
            stderr.Should().StartWith($"doclens models: bge-small-en-v1.5: {Path.GetFullPath(planted)} does not match the SHA-256 of "
                + "bge-small-en-v1.5; DOCLENS_MODEL_DIR's file was left as it is");
        }
        File.ReadAllText(planted).Should().Be("not a model", "a file in DOCLENS_MODEL_DIR is the user's and stays");
        Directory.EnumerateFileSystemEntries(corpus.DataDir).Should().BeEmpty("nothing was downloaded into the data directory");
    }

    /// <summary>Settings that leave no model for <c>doclens models</c> to fetch.</summary>
    private static readonly Dictionary<string, string?> _nothingLocal = new() { ["DOCLENS_EMBEDDINGS"] = "off", ["DOCLENS_RERANK"] = "off" };

    [Fact]
    public async Task Eval_WithNoFixture_IsRefused_WithTheProblemAndTheUsageLine()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        using var eval = new ServerProcess(null, corpus.DataDir, arguments: new[] { "eval" });

        var stderr = await eval.ExitWithinAsync(ServerProcess.ExitPatience);

        eval.ExitCode.Should().Be(2);
        stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().Equal("doclens eval: no fixture directory", EvalCommand.Usage);
    }

    [Fact]
    public async Task Eval_ScoresTheFixture_AsOneJsonObject_WithoutTouchingTheDataDirectory()
    {
        using var fixture = TestCorpus.CopyEvalFixture("tiny");
        using var eval = new ServerProcess(null, fixture.DataDir, arguments: new[] { "eval", fixture.FixtureDir, "--json" });

        var output = await eval.OutputAsync(ServerProcess.ExitPatience);
        var stderr = await eval.ExitWithinAsync(ServerProcess.ExitPatience);

        eval.ExitCode.Should().Be(0, stderr);
        var configurations = TestCorpus.ParseJson(output)["configurations"]!;
        configurations.Select(c => c["name"]!.Value<string>()).Should().Equal("keyword", "fuzzy");
        var overall = configurations[1]!["kinds"]!["overall"]!;
        new[] { "recall@8", "recall@20", "mrr", "ndcg@10" }.Select(m => overall[m]!.Value<double>()).Should().Equal(1, 1, 0.95, 0.9631);
        Directory.EnumerateFileSystemEntries(fixture.DataDir).Should().BeEmpty("an eval indexes into a directory of its own, never DOCLENS_DATA_DIR");
    }

    [Fact]
    public async Task Eval_ReadsWhichFilesAreDocuments_FromTheEnvironment()
    {
        using var fixture = TestCorpus.CopyEvalFixture("tiny");
        var environment = new Dictionary<string, string?> { ["DOCLENS_INCLUDE"] = "**/*.md" };
        using var eval = new ServerProcess(null, fixture.DataDir, environment, new[] { "eval", fixture.FixtureDir });

        var output = await eval.OutputAsync(ServerProcess.ExitPatience);
        var stderr = await eval.ExitWithinAsync(ServerProcess.ExitPatience);

        eval.ExitCode.Should().Be(2);
        output.Should().BeEmpty();
        stderr.Should().Be("doclens eval: question 'key': the corpus holds no document 'notes.txt'\n");
    }
}
