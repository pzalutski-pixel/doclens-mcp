using System.Text.RegularExpressions;
using FluentAssertions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// The three places a setting is written down — the parser, the registry
/// manifest and the README — say the same thing. A setting added to one and
/// forgotten in the others is the drift these tests exist to catch;
/// <see cref="EnvironmentConfig.Names"/> is the source, because
/// <see cref="EnvironmentConfig.Get"/> refuses any name that is not on it.
/// </summary>
public sealed class ManifestTests
{
    private static JObject ServerManifest() =>
        TestCorpus.ParseJson(File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "server.json")));

    private static string ReadmeText() => File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "README.md"));

    private static List<JToken> PackageVariables(JObject manifest, string registryType)
    {
        var package = manifest["packages"]!.Single(p => p["registryType"]!.Value<string>() == registryType);
        package["environmentVariables"].Should().NotBeNull($"the {registryType} package declares its environment");
        return package["environmentVariables"]!.ToList();
    }

    /// <summary>
    /// The README's Configuration table, read as name to default cell, with the
    /// backticks stripped. An empty result fails the tests that use it.
    /// </summary>
    private static Dictionary<string, string> ReadmeConfigurationTable()
    {
        var readme = ReadmeText();
        var section = readme.IndexOf("\n## Configuration\n", StringComparison.Ordinal);
        section.Should().BeGreaterThan(0, "the README has a Configuration section");
        var end = readme.IndexOf("\n## ", section + 1, StringComparison.Ordinal);
        var body = end < 0 ? readme[section..] : readme[section..end];

        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match row in Regex.Matches(body, @"^\| *`(DOCLENS_[A-Z_]+)` *\| *[^|]* *\| *([^|]*?) *\|", RegexOptions.Multiline))
            rows.Add(row.Groups[1].Value, row.Groups[2].Value.Trim('`'));   // columns: Variable | Description | Default
        return rows;
    }

    [Fact]
    public void EnvironmentConfig_RefusesASettingItDoesNotDeclare()
    {
        EnvironmentConfig.Names.Should().OnlyHaveUniqueItems();
        EnvironmentConfig.Names.Should().Contain("DOCLENS_CORPUS_PATH").And.Contain("DOCLENS_LOAD_TIMEOUT_SECONDS").And.HaveCount(22);
        var undeclared = () => EnvironmentConfig.Get("DOCLENS_NOT_A_SETTING");
        undeclared.Should().Throw<ArgumentOutOfRangeException>()
            .WithMessage("*add it to EnvironmentConfig.Names*");
    }

    [Fact]
    public void BothPackagesInServerJson_DeclareExactlyTheVariablesTheServerReads()
    {
        var manifest = ServerManifest();
        foreach (var registryType in new[] { "npm", "nuget" })
        {
            var names = PackageVariables(manifest, registryType).Select(v => v["name"]!.Value<string>()!).ToList();
            names.Should().Equal(EnvironmentConfig.Names,
                $"the {registryType} package lists every DOCLENS_* setting the server reads, in the parser's order");
        }
    }

    [Fact]
    public void TheReadmeConfigurationTable_ListsExactlyTheVariablesTheServerReads()
    {
        var table = ReadmeConfigurationTable();
        table.Keys.Should().BeEquivalentTo(EnvironmentConfig.Names,
            "the README documents every setting the server reads and no setting it does not");
    }

    [Fact]
    public void EveryDefaultInServerJson_IsTheDefaultTheReadmeStates()
    {
        var table = ReadmeConfigurationTable();
        foreach (var variable in PackageVariables(ServerManifest(), "npm"))
            CellStatesTheDefault(variable, table[variable["name"]!.Value<string>()!], "the README");
    }

    /// <summary>
    /// Whether a table cell states the default a server.json variable
    /// declares: its literal default, written the same way; or, for a setting
    /// with no default to pass, None or the default the server computes,
    /// which the variable's description then states as well.
    /// </summary>
    internal static void CellStatesTheDefault(JToken variable, string cell, string where)
    {
        var name = variable["name"]!.Value<string>()!;
        if (variable["default"] is { } declared)
        {
            cell.Should().Be(declared.Value<string>(), $"{name} has one default, stated the same way in {where} and server.json");
            return;
        }
        if (cell != "None")
        {
            variable["description"]!.Value<string>().Should().Contain(cell,
                $"{name}'s default is computed, so server.json passes no value and its description says what {where} says");
        }
    }

    /// <summary>
    /// A registry client may pass a declared default as the value, so every
    /// default in server.json is a literal the server takes without a warning
    /// and reads as exactly what it uses when the setting is unset. A default
    /// the server computes, such as the data directory or the thread count, is
    /// no value at all: it is left out, and the description states it.
    /// DOCLENS_EMBED_MODEL keeps the name as written for an endpoint, so for it
    /// the local profile the name selects is what is compared.
    /// </summary>
    [Fact]
    public void EveryDefaultInServerJson_IsALiteralTheServerTakes_AndReadsAsItsUnsetDefault()
    {
        var unset = DocLensConfig.Read(_ => null);
        var declared = 0;
        foreach (var registryType in new[] { "npm", "nuget" })
        {
            foreach (var variable in PackageVariables(ServerManifest(), registryType).Where(v => v["default"] != null))
            {
                declared++;
                var name = variable["name"]!.Value<string>()!;
                var value = variable["default"]!.Value<string>()!;
                var read = DocLensConfig.Read(n => n == name ? value : null);

                read.ConfigWarnings.Should().BeEmpty($"{name}={value} is a value the server takes");
                read.Should().BeEquivalentTo(unset, options => options.ComparingByMembers<DocLensConfig>().Excluding(c => c.EmbedModel),
                    $"{name}={value} is what the server uses with {name} unset");
                switch (variable["format"]!.Value<string>())
                {
                    case "number":
                        double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)
                            .Should().BeTrue($"{name} is declared a number");
                        break;
                    case "boolean":
                        value.Should().BeOneOf(new[] { "true", "false" }, $"{name} is declared a boolean");
                        break;
                }
            }
        }

        declared.Should().BeGreaterThan(0, "the manifest declares defaults to check");
        foreach (var computed in new[] { "DOCLENS_DATA_DIR", "DOCLENS_EMBED_THREADS" })
        {
            PackageVariables(ServerManifest(), "npm").Single(v => v["name"]!.Value<string>() == computed)["default"]
                .Should().BeNull($"{computed}'s default is computed where the server runs, so there is no value to declare");
        }
    }

    /// <summary>
    /// Both package blocks describe one server, so a setting cannot be
    /// documented one way for npx and another way for the .NET tool. The two
    /// environment blocks are compared whole: defaults, descriptions, formats
    /// and order included.
    /// </summary>
    [Fact]
    public void BothPackagesInServerJson_DeclareTheSameEnvironmentDownToTheDescription()
    {
        var manifest = ServerManifest();
        var npm = new JArray(PackageVariables(manifest, "npm")).ToString(Formatting.None);
        var nuget = new JArray(PackageVariables(manifest, "nuget")).ToString(Formatting.None);
        npm.Should().Be(nuget, "the npx package and the .NET tool package declare one environment, not two");
    }

    /// <summary>
    /// The registry schema server.json names caps the description and the title
    /// at 100 characters each. A longer one is refused when the manifest is
    /// published, which happens after the release tag exists; here it fails on
    /// the build instead.
    /// </summary>
    [Fact]
    public void TheManifestDescriptionAndTitle_FitTheRegistrySchemaItNames()
    {
        var manifest = ServerManifest();
        manifest["$schema"]!.Value<string>().Should()
            .Be("https://static.modelcontextprotocol.io/schemas/2025-12-11/server.schema.json",
                "the limits below are that schema's limits");
        manifest["description"]!.Value<string>()!.Length.Should().BeInRange(1, 100);
        manifest["title"]!.Value<string>()!.Length.Should().BeInRange(1, 100);
    }

    /// <summary>
    /// One version ships from three files. The release workflow refuses a tag
    /// that disagrees with any of them, but that check runs only once a tag
    /// exists; this one runs on every build.
    /// </summary>
    [Fact]
    public void OneVersion_IsWrittenInTheCsprojTheNpmPackageAndTheManifest()
    {
        var csproj = File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "src", "DocLensMcp.csproj"));
        var version = Regex.Match(csproj, "<Version>([^<]+)</Version>").Groups[1].Value;
        version.Should().MatchRegex(@"^\d+\.\d+\.\d+$", "the csproj carries the version NuGet publishes");

        var manifest = ServerManifest();
        manifest["version"]!.Value<string>().Should().Be(version, "server.json ships the csproj's version");
        foreach (var package in manifest["packages"]!)
            package["version"]!.Value<string>().Should().Be(version,
                $"the {package["registryType"]!.Value<string>()} package ships the same version");

        var npm = TestCorpus.ParseJson(File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "npm", "package.json")));
        npm["version"]!.Value<string>().Should().Be(version, "the launcher ships the same version");
        npm["mcpName"]!.Value<string>().Should().Be(manifest["name"]!.Value<string>(),
            "the launcher claims the registry name server.json owns");
    }

    /// <summary>
    /// How a client starts each package: the npm launcher with npx, and the
    /// NuGet tool with dnx, the .NET 10 runner that fetches and runs a tool
    /// package without installing it — never a command that needs the tool
    /// installed first.
    /// </summary>
    [Fact]
    public void EachPackage_NamesTheRunnerThatStartsIt()
    {
        var hints = ServerManifest()["packages"]!.ToDictionary(p => p["registryType"]!.Value<string>()!, p => p["runtimeHint"]!.Value<string>());
        hints.Should().Equal(new Dictionary<string, string?> { ["npm"] = "npx", ["nuget"] = "dnx" });
    }

    [Fact]
    public void OnlyTheApiKey_IsMarkedSecret()
    {
        foreach (var registryType in new[] { "npm", "nuget" })
        {
            var secret = PackageVariables(ServerManifest(), registryType)
                .Where(v => v["isSecret"] != null && v["isSecret"]!.Value<bool>())
                .Select(v => v["name"]!.Value<string>()!)
                .ToList();
            secret.Should().Equal(new[] { "DOCLENS_EMBED_API_KEY" }, $"the {registryType} package hides the one credential it reads and nothing else");
        }
    }

    [Fact]
    public void TheReadmeEndsWithTheRegistryMarkerNamingThisServer()
    {
        var name = ServerManifest()["name"]!.Value<string>();
        name.Should().Be("io.github.pzalutski-pixel/doclens");
        var lines = ReadmeText().TrimEnd('\n').Split('\n');
        lines[^1].Should().Be($"<!-- mcp-name: {name} -->",
            "the MCP registry reads ownership from the last line of the README");
    }
}
