using System.Text.RegularExpressions;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// The npm package page is the only documentation most installers ever read,
/// and nothing in a build fails when it goes stale. So every list on it is
/// asserted against the artefact that owns the list: the published tool
/// schemas, the settings the parser declares, the defaults the registry
/// manifest ships, and the runtime identifiers the project builds for. The
/// package manifest is locked the same way, because the fields npmjs.com
/// renders are fields no other test reads.
/// </summary>
public sealed class NpmReadmeTests
{
    private static string NpmDir => Path.Combine(TestCorpus.RepoRoot, "npm");

    private static string ReadmeText() =>
        File.ReadAllText(Path.Combine(NpmDir, "README.md")).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static JObject PackageJson() =>
        TestCorpus.ParseJson(File.ReadAllText(Path.Combine(NpmDir, "package.json")));

    private static JObject ServerManifest() =>
        TestCorpus.ParseJson(File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "server.json")));

    /// <summary>The body of one <c>##</c> section, heading included, up to the next one.</summary>
    private static string Section(string heading)
    {
        var readme = ReadmeText();
        var start = readme.IndexOf($"\n## {heading}\n", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, $"the npm page has a {heading} section");
        var end = readme.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return end < 0 ? readme[start..] : readme[start..end];
    }

    /// <summary>
    /// The Markdown tables in a section, each as its data rows, each row as its
    /// cells trimmed and unbackticked. A table is a run of lines starting with
    /// a pipe; the header row and the dashed separator are dropped.
    /// </summary>
    private static List<List<string[]>> TablesIn(string body)
    {
        var tables = new List<List<string[]>>();
        List<string[]>? current = null;
        foreach (var line in body.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith('|'))
            {
                current = null;
                continue;
            }

            if (current == null)
            {
                current = new List<string[]>();
                tables.Add(current);
                continue; // the header row
            }

            var cells = trimmed.Trim('|').Split('|').Select(cell => cell.Trim().Trim('`')).ToArray();
            if (cells.All(cell => cell.Length > 0 && cell.All(character => character is '-' or ':')))
                continue; // the separator row
            current.Add(cells);
        }

        return tables;
    }

    /// <summary>The tool counts the prose states are the registry's (<see cref="ToolCountProse"/>).</summary>
    [Fact]
    public void TheToolCountsInTheProse_AreTheRegistrys() =>
        ToolCountProse.AssertMatchesTheRegistry(ReadmeText(), "the npm page");

    [Fact]
    public void ToolTable_MatchesThePublishedSchemas()
    {
        var goldenPath = Path.Combine(AppContext.BaseDirectory, "Mcp", "ToolsListGolden.json");
        File.Exists(goldenPath).Should().BeTrue("the golden asset must be copied to the test output directory");
        var expected = ReadmeToolReference.RenderCompact(TestCorpus.ParseJson(File.ReadAllText(goldenPath)));

        var readme = ReadmeText();
        var start = readme.IndexOf(ReadmeToolReference.CompactStartMarker, StringComparison.Ordinal);
        var end = readme.IndexOf(ReadmeToolReference.CompactEndMarker, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "the npm page carries the compact-table start marker");
        end.Should().BeGreaterThan(start, "the end marker follows the start marker");

        var actual = readme[start..(end + ReadmeToolReference.CompactEndMarker.Length)];
        actual.Should().Be(expected,
            "the npm tool table is rendered from tools/list; regenerate the block by copying exactly this:\n"
            + "---8<---\n" + expected + "\n---8<---");

        expected.Split("| Read |").Length.Should().Be(5, "four of the five tools declare readOnlyHint");
    }

    /// <summary>
    /// The server's settings, their names and their defaults, as server.json
    /// ships them. The launcher's own two variables sit in a table of their
    /// own, so a reader can tell what the server reads from what this package
    /// reads, and neither list may absorb the other.
    /// </summary>
    [Fact]
    public void ConfigurationTable_ListsExactlyTheServerSettings()
    {
        var tables = TablesIn(Section("Configuration"));
        tables.Should().HaveCount(2, "the server's settings and the launcher's own variables are two tables");

        tables[0].Select(row => row[0]).Should().Equal(EnvironmentConfig.Names,
            "the npm page lists every setting the server reads, in the parser's order, and no setting it does not");

        var manifest = ServerManifest();
        var package = manifest["packages"]!.Single(p => p["registryType"]!.Value<string>() == "npm");
        var variables = package["environmentVariables"]!
            .ToDictionary(v => v["name"]!.Value<string>()!, StringComparer.Ordinal);

        foreach (var row in tables[0])
            ManifestTests.CellStatesTheDefault(variables[row[0]], row[1], "the npm page");

        tables[1].Select(row => row[0]).Should().Equal(new[] { "DOCLENS_BINARY", "DOCLENS_DOWNLOAD_TIMEOUT_MS" },
            "the launcher's own variables are the two the launcher reads, and they are not the server's");
        tables[1].Single(row => row[0] == "DOCLENS_DOWNLOAD_TIMEOUT_MS")[1].Should().Be("60000",
            "the stated default is DEFAULT_DOWNLOAD_TIMEOUT_MS in bin/doclens-mcp.js");
        File.ReadAllText(Path.Combine(NpmDir, "bin", "doclens-mcp.js"))
            .Should().Contain("DEFAULT_DOWNLOAD_TIMEOUT_MS = 60_000", "the page states the launcher's own default");
    }

    /// <summary>
    /// A reader checks the platform table before installing, so it names the
    /// six runtime identifiers the project builds for and no seventh. The list
    /// is the project's, the same one the release workflow loops over.
    /// </summary>
    [Fact]
    public void PlatformRows_AreTheRuntimeIdentifiersTheProjectBuildsFor()
    {
        var rows = TablesIn(Section("Platforms")).Single();

        rows.Select(row => row[2]).Should().Equal(BuildAndPackagingTests.ShippedRuntimeIdentifiers(),
            "every shipped runtime identifier has a row, spelled as the project spells it");

        foreach (var row in rows)
        {
            var expected = row[2].StartsWith("win", StringComparison.Ordinal) ? "Windows"
                : row[2].StartsWith("linux", StringComparison.Ordinal) ? "Linux" : "macOS";
            row[0].Should().Be(expected, $"{row[2]} is named by the operating system a reader recognises");
            row[2].Should().EndWith("-" + row[1], "the architecture column is the identifier's own suffix");
        }

        var node = PackageJson()["engines"]!["node"]!.Value<string>();
        node.Should().Be(">=18");
        Section("Platforms").Should().Contain($"Node `{node}`", "the page states the engine range the package declares");
    }

    /// <summary>
    /// The fields npmjs.com renders beside the page: where the source is, where
    /// a bug goes, and which platforms an install may land on. The licence
    /// files are listed in <c>files</c> but are not committed under npm/, so the
    /// release workflow's copy step is asserted here too: without it, npm would
    /// publish a tarball missing both.
    /// </summary>
    [Fact]
    public void PackageManifest_NamesTheRepositoryAndThePlatforms()
    {
        var package = PackageJson();
        var manifest = ServerManifest();
        var repository = manifest["repository"]!["url"]!.Value<string>()!;

        package["repository"]!["url"]!.Value<string>().Should().Be(repository, "one repository, named once");
        package["homepage"]!.Value<string>().Should().Be(repository, "the npm page links back to the source");
        package["bugs"]!["url"]!.Value<string>().Should().Be(repository + "/issues");

        package["os"]!.Select(value => value.Value<string>()!).Should().Equal(new[] { "win32", "linux", "darwin" },
            "npm refuses an install on a platform doclens publishes no binary for");
        package["cpu"]!.Select(value => value.Value<string>()!).Should().Equal(new[] { "x64", "arm64" },
            "the release builds both architectures and nothing else");
        package["files"]!.Select(value => value.Value<string>()!).Should().BeEquivalentTo(
            new[] { "bin", "README.md", "LICENSE", "NOTICE", "THIRD-PARTY-NOTICES.txt" },
            "the tarball carries the launcher, the page and the licence");

        var csproj = File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "src", "DocLensMcp.csproj"));
        var version = Regex.Match(csproj, "<Version>([^<]+)</Version>").Groups[1].Value;
        package["version"]!.Value<string>().Should().Be(version, "one version ships from the csproj");
        manifest["version"]!.Value<string>().Should().Be(version);

        var release = File.ReadAllLines(Path.Combine(TestCorpus.RepoRoot, ".github", "workflows", "release.yml"))
            .Select(line => line.Trim()).ToList();
        var copy = release.IndexOf("cp ../LICENSE ../NOTICE ../THIRD-PARTY-NOTICES.txt .");
        copy.Should().BeGreaterThan(0, "the licence files listed in `files` are copied into npm/ before publish");
        release[copy + 1].Should().Be("npm publish --provenance --access public || {",
            "the copy is the line before the publish it exists for, which names the trusted publishing it needs when npm refuses it");
    }
}
