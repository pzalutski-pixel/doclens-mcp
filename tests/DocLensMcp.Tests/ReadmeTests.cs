using System.Diagnostics;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// Every number, id and name the README states is derived here from artefacts a reader could run:
/// the published tool schemas, the bundled example corpus and the layer matrix. A statement the code
/// does not support fails a test; no test locks the wording of a sentence.
/// </summary>
public sealed class ReadmeTests
{
    private static string ReadmeText() => File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "README.md"));

    /// <summary>
    /// The README's tool tables list exactly the tools the server publishes, each once, so a tool
    /// added, renamed or removed shows up here.
    /// </summary>
    [Fact]
    public void TheToolTables_ListExactlyThePublishedTools()
    {
        var goldenPath = Path.Combine(AppContext.BaseDirectory, "Mcp", "ToolsListGolden.json");
        File.Exists(goldenPath).Should().BeTrue("the golden asset must be copied to the test output directory");
        var published = TestCorpus.ParseJson(File.ReadAllText(goldenPath))["result"]!["tools"]!
            .Select(tool => tool["name"]!.Value<string>()!).ToList();
        published.Should().HaveCount(5);

        var readme = ReadmeText().Replace("\r\n", "\n", StringComparison.Ordinal);
        var tools = readme[readme.IndexOf("\n## Tools\n", StringComparison.Ordinal)..];
        tools = tools[..tools.IndexOf("\n## ", 1, StringComparison.Ordinal)];
        var listed = tools.Split('\n')
            .Where(line => line.StartsWith("| `", StringComparison.Ordinal))
            .Select(line => line[3..line.IndexOf('`', 3)])
            .ToList();

        listed.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(published, "every published tool has one row, and no row names a tool that is not published");
    }

    /// <summary>
    /// The README names exactly the default include globs and the format registry's content types,
    /// so a reader knows what a folder corpus picks up, and it offers no extension doclens cannot read.
    /// </summary>
    [Fact]
    public void TheReadme_NamesExactlyTheDefaultIncludeGlobsAndFormats()
    {
        var globs = ConnectorSettings.DefaultIncludeGlobs;
        globs.Should().Equal(new[] { "**/*.md", "**/*.markdown", "**/*.txt", "**/*.html", "**/*.htm" },
            "this is the list the README's sentence is written from");
        var formats = Composition.Formats().ContentTypes;
        formats.Should().Equal(new[] { "text/markdown", "text/plain", "text/html" });

        var readme = ReadmeText();
        readme.Should().Contain(string.Join(", ", globs.Select(g => $"`{g}`")),
            "the README names every default glob, and in its order");
        readme.Should().Contain(string.Join(", ", formats.Select(f => $"`{f}`")),
            "the README names every content type the format registry holds");

        foreach (var other in new[] { ".rst", ".adoc", ".org", ".docx", ".pdf" })
            readme.Should().NotContain($"`{other}`", $"the README may not suggest doclens reads {other}");
    }

    /// <summary>
    /// The README's sentence on the shape of the code names exactly the keys of
    /// <see cref="ArchitectureTests.Allowed"/>, so a reader is never sent to a folder that is gone.
    /// The detector is proved on doctored copies of the text; the file itself is never edited.
    /// </summary>
    [Fact]
    public void TheArchitectureParagraph_NamesExactlyTheLayersTheTestsEnforce()
    {
        var readme = ReadmeText();
        LayersNamedInTheReadme(readme).Should().HaveCount(ArchitectureTests.Allowed.Count,
            "the sentence is found and read; an unparsed one would make every check below vacuous");
        LayerProblems(readme).Should().BeEmpty(
            "the README's clause naming the layers under `src/` is the dependency matrix in prose:\n"
            + string.Join("\n", LayerProblems(readme)));

        // The detector catches a layer dropped from the sentence and a layer invented for it.
        var dropped = readme.Replace("Storage, Ingestion", "Ingestion", StringComparison.Ordinal);
        dropped.Should().NotBe(readme, "the doctored copy must actually differ, or it proves nothing");
        LayerProblems(dropped).Should().Equal(new[] { "the sentence does not name Storage" });

        var invented = readme.Replace("Contracts, Tools", "Contracts, Quarantine, Tools", StringComparison.Ordinal);
        invented.Should().NotBe(readme);
        LayerProblems(invented).Should().Equal(
            new[] { "the sentence names Quarantine, which is not a layer under src/" });
    }

    /// <summary>
    /// What the README's layer sentence gets wrong against the matrix; empty when it matches.
    /// </summary>
    private static List<string> LayerProblems(string readme)
    {
        var named = LayersNamedInTheReadme(readme);
        var enforced = ArchitectureTests.Allowed.Keys;
        return enforced.Except(named, StringComparer.Ordinal)
            .Select(layer => $"the sentence does not name {layer}")
            .Concat(named.Except(enforced, StringComparer.Ordinal)
                .Select(name => $"the sentence names {name}, which is not a layer under src/"))
            .OrderBy(problem => problem, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The layer names in the README's clause about `src/`, from the em dash after it to the next.
    /// A parenthetical is prose about a layer, so "Application (Queries)" names
    /// Application; a layer is one capitalised word, so the rest of the sentence names none.
    /// </summary>
    private static List<string> LayersNamedInTheReadme(string readme)
    {
        const string opening = "`src/` — ";
        var start = readme.IndexOf(opening, StringComparison.Ordinal);
        if (start < 0)
            return new List<string>();
        var clause = readme[(start + opening.Length)..];
        var end = clause.IndexOf('—', StringComparison.Ordinal);
        if (end < 0)
            return new List<string>();
        return clause[..end]
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.Split(" (", StringSplitOptions.None)[0].Trim())
            .Where(name => name.Length > 0 && char.IsUpper(name[0]) && name.All(char.IsLetter))
            .ToList();
    }

    /// <summary>
    /// The setting that names the corpus, as the page shows it, a path is what the filesystem connector
    /// reads, and the refusal the page quotes is the one the registry composes from its connectors.
    /// </summary>
    [Fact]
    public void TheReadme_NamesTheCorpusSetting_AndAPathIsAFolder()
    {
        var readme = ReadmeText();
        readme.Should().Contain("`DOCLENS_CORPUS_PATH`", "the setting that names the corpus");
        SourceSpecParser.Parse(TestCorpus.RepoRoot).Scheme.Should().Be("file",
            "a path is a path; the filesystem connector answers for it");
        readme.Should().Contain($"\"{Composition.Connectors().WhatACorpusPathMayBe}\"",
            "the refusal the page quotes is the one the registry composes from its connectors");
    }

    /// <summary>The tool counts the prose states are the registry's (<see cref="ToolCountProse"/>).</summary>
    [Fact]
    public void TheToolCountsInTheProse_AreTheRegistrys() =>
        ToolCountProse.AssertMatchesTheRegistry(ReadmeText(), "the README");

    /// <summary>
    /// The source ids the README lists for the example handbook are the ids the
    /// real connector returns for that folder, in that order.
    /// </summary>
    [Fact]
    public async Task TheFolderExample_ResolvesToTheSourceIdsItShows()
    {
        var root = Path.Combine(TestCorpus.RepoRoot, "examples", "handbook");
        var listing = (await new FileSystemConnector(root, TestConnectors.Settings()).ListAsync(CancellationToken.None)).Items;
        listing.Select(source => source.Id).Should().Equal(
            new[] { "README.md", "memos/2026-03-contractor-staging.md", "policies/access.md", "runbooks/staging.md" },
            "the ids are paths relative to the corpus root, with forward slashes");

        var readme = ReadmeText();
        foreach (var id in listing.Select(source => source.Id))
            readme.Should().Contain($"`{id}`", "the README shows the ids the connector just returned");
    }

    /// <summary>
    /// The sync cost the README quotes, re-measured with real time and a generous margin rather than
    /// through a seam: it catches a regression to re-reading the whole corpus per answer, not a slow
    /// machine. The README's numbers are rounded medians of the same runs.
    /// </summary>
    [Fact]
    public async Task SyncCost_StaysWithinAGenerousMarginOfWhatTheReadmeStates_NotASeam()
    {
        using var corpus = TestCorpus.Copy("scheduler");
        using var tools = await corpus.LoadedAsync();
        Directory.GetFiles(corpus.Root, "*.md", SearchOption.AllDirectories).Length
            .Should().Be(4, "the README says the timing corpus is four files");

        var unchanged = await MedianMapMillisecondsAsync(tools, corpus, edit: false);
        tools.LastSyncReport!.SourcesChanged.Should().Be(0, "nothing was edited, so nothing is re-ingested");
        var edited = await MedianMapMillisecondsAsync(tools, corpus, edit: true);
        tools.LastSyncReport!.SourcesChanged.Should().Be(1, "one edited file re-ingests exactly that file");

        unchanged.Should().BeLessThan(50, $"verifying four unchanged sources is hashing, not ingestion; measured {unchanged:F1} ms");
        edited.Should().BeLessThan(300, $"one edited file re-ingests one file; measured {edited:F1} ms");

        ReadmeText().Should().Contain("4-file", "the README states the size of the corpus it times");
    }

    private static async Task<double> MedianMapMillisecondsAsync(TestTools tools, TestCorpus corpus, bool edit)
    {
        var samples = new List<double>();
        for (var round = 0; round < 7; round++)
        {
            if (edit)
                corpus.WriteSource("docs/scheduler.md", corpus.ReadSource("docs/scheduler.md") + $"\n\nRound {round}.\n");
            var stopwatch = Stopwatch.StartNew();
            var map = TestCorpus.ToJObject(await tools.MapAsync(CancellationToken.None));
            stopwatch.Stop();
            map["success"]!.Value<bool>().Should().BeTrue("the timed call is a real answer");
            if (round > 0)   // the first call of each phase warms the code paths
                samples.Add(stopwatch.Elapsed.TotalMilliseconds);
        }
        samples.Sort();
        return samples[samples.Count / 2];
    }
}
