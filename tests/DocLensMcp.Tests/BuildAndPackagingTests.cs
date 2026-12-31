using System.Xml.Linq;
using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// How doclens is built and shipped, asserted against the files that decide it
/// rather than against a workflow's command line. A publish setting that lives
/// in a workflow is a setting two workflows can disagree about, and the
/// disagreement only shows up in a released binary; a publish setting in the
/// project is the same for every caller of <c>dotnet publish -r &lt;rid&gt;</c>.
/// These tests lock the project's answer and then prove no workflow overrides
/// it on the command line.
/// </summary>
public sealed class BuildAndPackagingTests
{
    private static readonly string[] _publishOverrides =
    {
        "PublishSingleFile", "SelfContained", "IncludeNativeLibrariesForSelfExtract",
        "EnableCompressionInSingleFile", "InvariantGlobalization", "PublishTrimmed",
        "DebugType", "PackAsTool", "RuntimeIdentifier"
    };

    private static string WorkflowsDir => Path.Combine(TestCorpus.RepoRoot, ".github", "workflows");

    /// <summary>
    /// The runtime identifiers the project ships, in the order it names them.
    /// One locked restore covers every publish because the list lives here, so
    /// this is the list a workflow loops over and the list the npm page prints.
    /// </summary>
    internal static string[] ShippedRuntimeIdentifiers()
    {
        var project = XDocument.Load(Path.Combine(TestCorpus.RepoRoot, "src", "DocLensMcp.csproj"));
        return project.Root!.Elements("PropertyGroup")
            .Where(g => g.Attribute("Condition") == null)
            .Elements("RuntimeIdentifiers").Single().Value.Trim().Split(';');
    }

    private static XElement PublishGroup()
    {
        var project = XDocument.Load(Path.Combine(TestCorpus.RepoRoot, "src", "DocLensMcp.csproj"));
        return project.Root!.Elements("PropertyGroup")
            .Single(g => (string?)g.Attribute("Condition") == "'$(RuntimeIdentifier)' != ''");
    }

    /// <summary>The properties the project sets for every build, whatever its runtime identifier.</summary>
    private static Dictionary<string, string> UnconditionedProperties() =>
        XDocument.Load(Path.Combine(TestCorpus.RepoRoot, "src", "DocLensMcp.csproj")).Root!.Elements("PropertyGroup")
            .Where(g => g.Attribute("Condition") == null)
            .SelectMany(g => g.Elements())
            .ToDictionary(e => e.Name.LocalName, e => e.Value.Trim(), StringComparer.Ordinal);

    /// <summary>
    /// The exact set of properties a runtime-identified publish turns on, and
    /// their exact values. A property added fails here, and so does a value
    /// quietly flipped.
    /// </summary>
    [Fact]
    public void ThePublishPropertyGroup_IsConditionedOnTheRuntimeIdentifier_AndSaysExactlyThis()
    {
        var settings = PublishGroup().Elements()
            .ToDictionary(e => e.Name.LocalName, e => e.Value.Trim(), StringComparer.Ordinal);

        settings.Should().Equal(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PublishSingleFile"] = "true",
            ["SelfContained"] = "true",
            ["IncludeNativeLibrariesForSelfExtract"] = "true",
            ["EnableCompressionInSingleFile"] = "false",
            ["InvariantGlobalization"] = "false",
            ["PublishTrimmed"] = "false",
            ["DebugType"] = "embedded"
        });
    }

    /// <summary>
    /// The compiler still writes doclens.xml, since the build finds unnecessary usings only while it does; the project
    /// keeps the file out of every publish, from which the release archives and the tool package are made.
    /// </summary>
    [Fact]
    public void TheBuildWritesTheDocumentationFile_ForItsAnalyzers_AndNoPublishShipsIt()
    {
        var shared = XDocument.Load(Path.Combine(TestCorpus.RepoRoot, "Directory.Build.props"));

        shared.Descendants("GenerateDocumentationFile").Single().Value.Should().Be("true");
        File.Exists(Path.Combine(AppContext.BaseDirectory, "doclens.xml")).Should().BeTrue("the build these tests run on wrote it beside doclens.dll");
        UnconditionedProperties()["PublishDocumentationFile"].Should().Be("false", "the archives and the package are both made from a publish");
    }

    /// <summary>
    /// The tool is one package for every platform. The SDK makes a package per
    /// runtime identifier, and one that names them, when a pack sees
    /// RuntimeIdentifiers or ToolPackageRuntimeIdentifiers, so the pack sees
    /// neither; a restore still sees the six, which the lock file has a target
    /// for each of. The pack has no runtime identifier, so none of the publish
    /// group reaches it. No .snupkg is asked for: the package holds the RID-less
    /// build's portable PDB beside doclens.dll.
    /// </summary>
    [Fact]
    public void TheToolIsOnePackageForEveryPlatform_WithNoSymbolPackage()
    {
        var project = XDocument.Load(Path.Combine(TestCorpus.RepoRoot, "src", "DocLensMcp.csproj"));
        var unconditioned = UnconditionedProperties();

        unconditioned["PackAsTool"].Should().Be("true", "the .NET tool is packed, and every build of it is one");
        unconditioned["ToolCommandName"].Should().Be("doclens");
        ((string?)project.Descendants("RuntimeIdentifiers").Should().ContainSingle().Which.Attribute("Condition"))
            .Should().Be("'$(_IsPacking)' != 'true' or '$(MSBuildIsRestoring)' == 'true'", "a pack that sees the list makes seven packages");
        foreach (var property in new[] { "ToolPackageRuntimeIdentifiers", "CreateRidSpecificToolPackages", "IncludeSymbols", "SymbolPackageFormat" })
            project.Descendants(property).Should().BeEmpty($"{property} would add packages to the one");
        unconditioned.Should().NotContainKey("DebugType", "the RID-less build keeps a portable PDB");
        unconditioned.Should().NotContainKey("PublishSingleFile");
        unconditioned.Should().NotContainKey("InvariantGlobalization",
            "one globalization mode for every build: the test project never asked for the invariant one");
    }

    /// <summary>
    /// llama.cpp ships beside the executable, not inside it. LLamaSharp.Backend.Cpu
    /// adds its natives as Content linked to runtimes/&lt;rid&gt;/native/, and
    /// LLamaSharp looks for them under the application's own directory; inside the
    /// single-file bundle they would be extracted to a folder it never looks in,
    /// and no model would load. The same items are never packed as content files,
    /// where the CPU variants' shared file names collide (NU5118). The item is
    /// named by the package's folder, which GeneratePathProperty defines.
    /// </summary>
    [Fact]
    public void LlamaCpp_StaysOutOfTheSingleFileBundle_AndOutOfThePackageContent()
    {
        var project = XDocument.Load(Path.Combine(TestCorpus.RepoRoot, "src", "DocLensMcp.csproj"));

        var reference = project.Descendants("PackageReference")
            .Single(r => (string?)r.Attribute("Include") == "LLamaSharp.Backend.Cpu");
        ((string?)reference.Attribute("GeneratePathProperty")).Should().Be("true", "it defines $(PkgLLamaSharp_Backend_Cpu)");

        var content = project.Descendants("Content").Should().ContainSingle().Which;
        content.Attributes().ToDictionary(a => a.Name.LocalName, a => a.Value, StringComparer.Ordinal)
            .Should().Equal(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Update"] = "$(PkgLLamaSharp_Backend_Cpu)/LLamaSharpRuntimes/**",
                ["ExcludeFromSingleFile"] = "true",
                ["Pack"] = "false"
            });
        content.Parent!.Attribute("Condition").Should().BeNull("the RID-less build and every RID publish carry the same items");
    }

    /// <summary>
    /// The point of the conditioned group: a workflow publishes with a
    /// configuration, a runtime identifier and an output directory, and states
    /// nothing else. A <c>-p:</c> override on a publish line is the drift this
    /// whole arrangement exists to prevent.
    /// </summary>
    [Fact]
    public void NoWorkflow_OverridesAPublishSettingOnTheCommandLine()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(WorkflowsDir, "*.yml").OrderBy(f => f, StringComparer.Ordinal))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (var property in _publishOverrides)
                {
                    if (lines[i].Contains($"-p:{property}", StringComparison.Ordinal))
                        offenders.Add($"{Path.GetFileName(file)}:{i + 1}: -p:{property}");
                }
            }
        }

        offenders.Should().BeEmpty("publish settings belong in src/DocLensMcp.csproj:\n" + string.Join("\n", offenders));
    }

    /// <summary>
    /// Both workflows publish the same way, and the way is the short one. The
    /// publish lines are read back so an edit that adds a flag to one of them
    /// fails here. Each one is also preceded by the locked restore it depends
    /// on: <c>--no-restore</c> on a publish that nothing restored for would
    /// build against whatever NuGet resolved that morning, which is the
    /// opposite of what a lock file is for.
    /// </summary>
    [Fact]
    public void EveryPublishLine_PassesOnlyConfigurationRuntimeOutputAndNoRestore_AfterALockedRestore()
    {
        var found = 0;
        foreach (var file in Directory.EnumerateFiles(WorkflowsDir, "*.yml").OrderBy(f => f, StringComparer.Ordinal))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var start = lines[i].IndexOf("dotnet publish", StringComparison.Ordinal);
                if (start < 0)
                    continue;
                found++;
                var where = $"{Path.GetFileName(file)}:{i + 1}";
                lines[i][start..].Trim().Should().Be(
                    "dotnet publish src/DocLensMcp.csproj -c Release -r \"$RID\" -o \"publish/$RID\" --no-restore",
                    $"{where} must publish exactly as every other caller does");
                i.Should().BeGreaterThan(0, $"{where} has no line before it to restore on");
                lines[i - 1].Trim().Should().Be("dotnet restore src/DocLensMcp.csproj --locked-mode",
                    $"{where} publishes with --no-restore, so the line above it is the locked restore");
            }
        }

        found.Should().Be(4,
            "ci.yml publishes for the runner, for the npm launcher and across the six RIDs; release.yml ships them");
    }

    /// <summary>
    /// The restore that precedes a publish carries no runtime identifier, and
    /// it cannot: <c>dotnet restore -r &lt;rid&gt;</c> sets <c>RuntimeIdentifiers</c>
    /// (plural) to that one RID, and a lock file holding all six is then
    /// "inconsistent with the project dependencies" (NU1004). The six live in
    /// the project instead, so one locked restore covers every publish.
    /// </summary>
    [Fact]
    public void TheProjectNamesTheSixShippedRuntimeIdentifiers_AndTheWorkflowsPublishExactlyThose()
    {
        var declared = ShippedRuntimeIdentifiers();

        declared.Should().Equal("win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64");

        var loops = Directory.EnumerateFiles(WorkflowsDir, "*.yml")
            .SelectMany(File.ReadAllLines)
            .Where(l => l.Contains("for RID in ", StringComparison.Ordinal))
            .Select(l => l[(l.IndexOf("for RID in ", StringComparison.Ordinal) + 11)..].Replace("; do", "", StringComparison.Ordinal).Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        loops.Should().ContainSingle("ci.yml and release.yml publish the same six, spelled the same way")
            .Which.Split(' ').Should().Equal(declared, "the project's RID list is the one the workflows loop over");
    }

    /// <summary>
    /// A hand-run registry publish states a tag, and the job checks out that
    /// tag's commit. Nothing else ties the two together, so the version the
    /// registry is told is the one in the checked-out csproj: a mismatched tag
    /// would publish one release's code under another release's number. The
    /// guard is read back here because nothing else in the suite runs that file.
    /// </summary>
    [Fact]
    public void AHandRunRegistryPublish_FailsUnlessTheDispatchedTagIsTheCsprojVersion()
    {
        var lines = File.ReadAllLines(Path.Combine(WorkflowsDir, "publish-mcp-registry.yml"))
            .Select(l => l.Trim()).ToList();

        lines.Should().Contain("DISPATCHED_TAG: ${{ github.event_name == 'workflow_dispatch' && inputs.tag || '' }}",
            "the tag reaches the script as an environment variable, not as an interpolation inside it");
        lines.Should().Contain("if [ -n \"$DISPATCHED_TAG\" ] && [ \"${DISPATCHED_TAG#v}\" != \"$VERSION\" ]; then",
            "a leading v is stripped, and the workflow_run path has no tag to check");
        lines.Should().Contain(
            "echo \"::error::tag $DISPATCHED_TAG does not match <Version>$VERSION</Version> in src/DocLensMcp.csproj\"");

        var guard = lines.IndexOf("if [ -n \"$DISPATCHED_TAG\" ] && [ \"${DISPATCHED_TAG#v}\" != \"$VERSION\" ]; then");
        lines[guard + 2].Should().Be("exit 1", "the mismatch is fatal, not a warning");
        lines.IndexOf("VERSION=$(grep -oP '(?<=<Version>)[^<]+' src/DocLensMcp.csproj)")
            .Should().BeLessThan(guard, "the version is read before it is compared");
    }

    /// <summary>
    /// A release is made from a commit of main that CI has already passed on, or
    /// it is not made at all. This workflow runs when a v* tag is pushed, which
    /// nothing else gates — a tag can be pushed on any commit, including one
    /// whose tests never ran — so the gates are steps of their own, and they are
    /// read back here because nothing in the suite runs that file.
    /// </summary>
    [Fact]
    public void TheReleaseWorkflow_RefusesToShipACommitWithNoSuccessfulCiRun()
    {
        var lines = ReleaseLines();

        var trigger = lines.IndexOf("on:");
        lines.Skip(trigger + 1).Take(2).Should().Equal(new[] { "push:", "tags: ['v*']" }, "a pushed v* tag, and nothing else, starts a release");
        var onMain = lines.IndexOf("if ! git merge-base --is-ancestor \"$GITHUB_SHA\" FETCH_HEAD; then");
        lines[onMain - 1].Should().Be("git fetch --quiet origin main", "the tagged commit is compared with main as it is now");
        lines[onMain + 2].Should().Be("exit 1", "a tag off main is fatal, not a warning");

        const string lookup =
            "NEWEST=$(gh run list --repo \"$GITHUB_REPOSITORY\" --commit \"$GITHUB_SHA\" --workflow ci.yml --status completed --limit 1 --json conclusion --jq '.[0].conclusion // \"none\"')";
        lines.Should().Contain(lookup, "the newest finished run is looked up for this exact commit, in this workflow");
        var guard = lines.IndexOf("if [ \"$NEWEST\" != \"success\" ]; then");
        guard.Should().Be(lines.IndexOf(lookup) + 1, "the answer is compared on the line right after it is taken");
        lines[guard + 1].Should().Be(
            "echo \"::error::The newest finished ci.yml run for $GITHUB_SHA is '$NEWEST'; refusing to release.\"");
        lines[guard + 2].Should().Be("exit 1", "a failed run, or none, is fatal and not a warning");
        ReleaseJobPermissions().Should().Contain("actions: read # gh run list, to find this commit's CI run");
    }

    /// <summary>
    /// The sources being good is not the artifact being good. The published
    /// linux-x64 binary is started once over stdio and has to publish the tool
    /// surface before a single asset is uploaded.
    /// </summary>
    [Fact]
    public void TheReleaseWorkflow_RunsThePublishedBinaryOnce_BeforeAnythingIsUploaded()
    {
        var lines = ReleaseLines();

        lines.Should().Contain(
            "ANSWER=$(printf '%s\\n' '{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}' | ./publish/linux-x64/doclens)",
            "the asset that ships is the binary that is run, over the same pipe a client uses");
        const string count = "TOOLS=$(printf '%s\\n' \"$ANSWER\" | jq -r 'select(.id == 1) | .result.tools | length')";
        lines.Should().Contain(count);
        var check = lines.IndexOf("if [ \"$TOOLS\" != \"5\" ]; then");
        check.Should().Be(lines.IndexOf(count) + 1,
            "the five tools the registry publishes are checked on the line right after the count is taken");
        lines[check + 2].Should().Be("exit 1");

        lines.IndexOf("- name: Run the published linux-x64 binary once")
            .Should().BeLessThan(lines.IndexOf("- name: Create the GitHub release with its assets"),
                "a binary that cannot start must not reach a release page");
    }

    /// <summary>
    /// The suite's Test step never loads llama.cpp: its tests use stand-in models. So every
    /// CI job that publishes a binary or installs the tool has it fetch the
    /// default model itself and run it once, and fails on "did not load"; the
    /// release does the same for the linux-x64 binary and the tool it ships,
    /// before anything is uploaded.
    /// </summary>
    [Fact]
    public void EveryJobThatBuildsWhatShips_LoadsTheDefaultModelInIt_AndTheReleaseDoesBeforeUpload()
    {
        var shipping = CiJobs().Where(j => j.Lines.Any(l => l.StartsWith("dotnet publish ", StringComparison.Ordinal)
                || l.StartsWith("dotnet tool install ", StringComparison.Ordinal))).ToList();

        shipping.Select(j => j.Name).Should().Equal("build-and-test", "nuget-tool", "npm-launcher", "publish-all-rids");
        foreach (var (job, lines) in shipping)
        {
            lines.Should().Contain(l => l.Contains(" models --check 2>&1)\" || {", StringComparison.Ordinal), $"{job} runs the check");
            lines.Should().Contain(l => l.StartsWith("if echo \"$out\" | grep -q 'did not load'; then", StringComparison.Ordinal),
                $"{job} fails on a model that did not load");
            lines.Should().Contain(l => l.StartsWith("echo \"$out\" | grep -q '^bge-small-en-v1.5: 384 dimensions' ||", StringComparison.Ordinal),
                $"{job} requires the default model's own answer");
            lines.Should().Contain("uses: actions/cache@0057852bfaa89a56745cba8c7296529d2fc39830 # v4.3.0", $"{job} caches the model");
            lines.Should().Contain("key: doclens-models-${{ hashFiles('src/Configuration/ModelProfile.cs') }}",
                "the file that pins the models is the cache key");
        }

        var release = ReleaseLines();
        var load = release.IndexOf("- name: Load the default embedding model in the linux-x64 binary and the tool");
        load.Should().BeGreaterThan(release.IndexOf("- name: Run the published linux-x64 binary once"));
        load.Should().BeLessThan(release.IndexOf("- name: Create the GitHub release with its assets"),
            "a binary that cannot load a model must not reach a release page");
        release.Should().Contain("dotnet tool install DocLensMcp --version \"$VERSION\" --source ./artifacts --tool-path \"$RUNNER_TEMP/tool\"",
            "the tool is installed from the package this run made, and from no feed");
        release.Should().Contain("for BIN in ./publish/linux-x64/doclens \"$RUNNER_TEMP/tool/doclens\"; do");
        release.Should().Contain("if echo \"$out\" | grep -q 'did not load'; then echo \"::error::$BIN did not load llama.cpp\"; exit 1; fi");
    }

    /// <summary>
    /// What a user runs is tested with the model a user runs. Every job that tests the source runs the tests
    /// marked <see cref="ModelFactAttribute"/> once more with the model there, and fails when none passed, which is how
    /// a skip or a filter that finds nothing shows; and one job scores every fixture with it, at the pinned actions.
    /// </summary>
    [Fact]
    public void Ci_RunsTheModelTestsWithTheModel_AndScoresEveryFixtureWithIt()
    {
        var jobs = CiJobs();
        var tested = jobs.Single(j => j.Name == "build-and-test").Lines;
        var test = tested.IndexOf("- name: Test with the default embedding model");
        test.Should().BeGreaterThan(tested.IndexOf("- name: Load the default embedding model in the published binary"),
            "that step leaves the model where this one reads it");
        var step = tested.Skip(test + 1).TakeWhile(l => !l.StartsWith("- name: ", StringComparison.Ordinal)).ToList();
        step.Should().Contain($"{ModelFactAttribute.Variable}: ${{{{ runner.temp }}}}/doclens-data/models");
        step.Should().Contain(l => l.Contains($"--filter 'FullyQualifiedName~{nameof(Mcp.RealModelTests)}'", StringComparison.Ordinal));
        step.Should().Contain(l => l.StartsWith("echo \"$out\" | grep -Eq 'Passed: +[1-9]' || {", StringComparison.Ordinal));

        var eval = jobs.Single(j => j.Name == "eval-with-model").Lines;
        eval.Should().Contain("run: bash eval/run.sh");
        eval.Where(l => l.StartsWith("uses: actions/cache@", StringComparison.Ordinal)).Should().HaveCount(2, "the model and the vectors")
            .And.AllBe("uses: actions/cache@0057852bfaa89a56745cba8c7296529d2fc39830 # v4.3.0");
    }

    /// <summary>
    /// The release makes one NuGet package and pushes that one, by its name, so
    /// a pack that made others would not publish them. CI fails such a pack
    /// before a release can start, and one that lacks a platform's libraries.
    /// Nothing looks for a .snupkg.
    /// </summary>
    [Fact]
    public void TheReleaseWorkflow_PacksAndPushesOnePackage_WhichCiHasFoundWhole()
    {
        var lines = ReleaseLines();

        lines.Should().Contain("run: dotnet pack src/DocLensMcp.csproj --configuration Release --no-restore --output ./artifacts");
        lines.Where(l => !l.StartsWith('#')).Should().NotContain(l => l.Contains("snupkg", StringComparison.Ordinal),
            "no step uploads or pushes a symbol package");
        lines.Should().Contain("path: ./artifacts/*.nupkg", "the package travels to the push job");
        lines.Where(l => l.StartsWith("dotnet nuget push ", StringComparison.Ordinal))
            .Should().Equal("dotnet nuget push \"./artifacts/DocLensMcp.$VERSION.nupkg\" \\");

        var tool = CiJobs().Single(j => j.Name == "nuget-tool").Lines;
        tool.Should().Contain(l => l.StartsWith("[ \"$made\" = \"DocLensMcp.$VERSION.nupkg\" ] || {", StringComparison.Ordinal), "one package and no other");
        tool.Should().Contain("for LIBRARY in llama e_sqlite3; do", "each of the six platforms finds its own libraries in it");
    }

    /// <summary>
    /// The macOS archives are published on Linux, where the SDK signs each
    /// macOS executable ad hoc with its own signer, and Apple Silicon runs no
    /// arm64 executable without a valid signature. So the very files the
    /// release job made go to a Mac, which builds nothing of its own: codesign
    /// verifies the executable in both macOS archives, and the osx-arm64
    /// binary and the .NET tool each load the default model. The release page
    /// and the NuGet push wait for that job,
    /// and the npm launcher, which downloads from the release page, waits for
    /// the upload. Every action the workflow uses is pinned to a commit.
    /// </summary>
    [Fact]
    public void TheReleaseWorkflow_RunsTheMacExecutablesItShipsOnAMac_BeforeAnythingIsUploadedOrPushed()
    {
        var jobs = Jobs("release.yml");
        jobs.Select(j => j.Name).Should().Equal("build-and-test", "check-macos", "github-release", "publish-nuget", "publish-npm");
        var job = jobs.ToDictionary(j => j.Name, j => j.Lines, StringComparer.Ordinal);

        var mac = job["check-macos"];
        mac.Should().Contain("needs: build-and-test").And.Contain("runs-on: macos-latest");
        mac.Should().Contain(l => l.StartsWith("[ \"$(uname -m)\" = \"arm64\" ] ||", StringComparison.Ordinal),
            "the binaries run on Apple Silicon, which refuses an arm64 executable without a valid signature");
        mac.Should().Contain("name: release-assets").And.Contain("name: nuget-package",
            "the check takes the archives and the package the release job made");
        mac.Should().NotContain(l => l.Contains("dotnet publish", StringComparison.Ordinal) || l.Contains("dotnet pack", StringComparison.Ordinal),
            "it checks what ships and builds nothing of its own");
        mac.Should().Contain("for OSX_RID in osx-x64 osx-arm64; do");
        mac.Should().Contain("tar -xzf \"assets/doclens-$VERSION-$OSX_RID.tar.gz\" -C \"check/$OSX_RID\"");
        mac.Should().Contain("BIN=\"check/$OSX_RID/doclens\"");
        mac.Should().Contain("codesign --verify --verbose=2 \"$BIN\" || { echo \"::error::$BIN carries no valid signature\"; exit 1; }");
        const string source = "--source ./artifacts --source https://api.nuget.org/v3/index.json --tool-path \"$RUNNER_TEMP/tool\"";
        mac.Should().Contain($"dotnet tool install DocLensMcp --version \"$VERSION\" {source}",
            "nuget.org does not hold this version yet, so the tool is the release job's, and a Mac's SDK takes its app host from there");
        var tool = CiJobs().Single(j => j.Name == "nuget-tool").Lines;
        tool.Should().Contain("os: [ubuntu-latest, ubuntu-24.04-arm, windows-latest, macos-latest]", "what the release does on a Mac, CI has done before");
        tool.Should().Contain($"dotnet tool install DocLensMcp --version \"$VERSION\" {source}");
        tool.Should().Contain(l => l.StartsWith("VERSION=\"$(sed ", StringComparison.Ordinal) && l.EndsWith("-ci\"", StringComparison.Ordinal),
            "a version nuget.org never holds, so the package installed is the one packed");
        mac.Should().Contain("for BIN in ./check/osx-arm64/doclens \"$RUNNER_TEMP/tool/doclens\"; do");
        mac.Should().Contain(l => l.Contains(" models --check 2>&1)\" || {", StringComparison.Ordinal));
        mac.Should().Contain(l => l.StartsWith("if echo \"$out\" | grep -q 'did not load'; then", StringComparison.Ordinal));
        mac.Should().Contain(l => l.StartsWith("echo \"$out\" | grep -q '^bge-small-en-v1.5: 384 dimensions' ||", StringComparison.Ordinal));

        job["build-and-test"].Should().Contain("name: release-assets", "the archives travel to the check as a workflow artifact");
        job["build-and-test"].Should().NotContain(l => l.Contains("gh release ", StringComparison.Ordinal),
            "the job that builds the assets does not ship them");
        job["github-release"].Should().Contain("needs: [build-and-test, check-macos]")
            .And.Contain("gh release create \"$GITHUB_REF_NAME\" ./assets/* --verify-tag --title \"DocLens $VERSION\" "
                + "--notes-file \"$RUNNER_TEMP/notes.md\" --repo \"$GITHUB_REPOSITORY\"",
                "the release is made for the pushed tag, with the archives and the version's CHANGELOG entry as its notes")
            .And.Contain("gh release upload \"$GITHUB_REF_NAME\" ./assets/* --clobber --repo \"$GITHUB_REPOSITORY\"",
                "a run started again uploads over the release it already made");
        job["publish-nuget"].Should().Contain("needs: [build-and-test, check-macos]");
        job["publish-npm"].Should().Contain("needs: github-release", "the launcher downloads the archives from the release page");
        jobs.Where(j => j.Lines.Any(l => l.StartsWith("contents: write", StringComparison.Ordinal))).Select(j => j.Name)
            .Should().Equal(new[] { "github-release" }, "only the job that makes the release may write one");

        foreach (var uses in jobs.SelectMany(j => j.Lines).Where(l => l.StartsWith("uses: ", StringComparison.Ordinal)))
            uses.Should().MatchRegex(@"^uses: [A-Za-z-]+/[A-Za-z-]+@[0-9a-f]{40} # v\d+\.\d+\.\d+$", "every action is pinned to a commit");
    }

    /// <summary>
    /// The release publishes through trusted publishing, so the workflow reads no secret at all. Each publishing job
    /// proves who it is with the workflow's OIDC token: NuGet/login trades it for an API key of the account the
    /// nuget.org policy belongs to, which lasts an hour and is asked for just before the pushes, and npm trades it
    /// itself, which needs npm 11.5.1 or later on Node 22.14 or later, so a newer npm is installed before it publishes.
    /// </summary>
    [Fact]
    public void TheReleaseWorkflow_PublishesThroughTrustedPublishing_AndReadsNoSecret()
    {
        File.ReadAllLines(Path.Combine(WorkflowsDir, "release.yml"))
            .Should().NotContain(l => l.Contains("secrets.", StringComparison.Ordinal), "no publishing key or token is stored");
        var job = Jobs("release.yml").ToDictionary(j => j.Name, j => j.Lines, StringComparer.Ordinal);

        var nuget = job["publish-nuget"];
        nuget.Should().Contain("id-token: write # trusted publishing proves this job's identity to nuget.org with GitHub's OIDC token");
        var login = nuget.IndexOf("uses: NuGet/login@8d196754b4036150537f80ac539e15c2f1028841 # v1.2.0");
        login.Should().BeGreaterThan(0, "NuGet/login trades the OIDC token for a short-lived API key");
        nuget[login - 1].Should().Be("id: login");
        nuget.Skip(login + 1).Take(2).Should().Equal("with:", "user: pzalutski");
        var key = nuget.IndexOf("NUGET_API_KEY: ${{ steps.login.outputs.NUGET_API_KEY }}");
        key.Should().BeGreaterThan(login, "the pushes use the key the login just made");
        nuget.Skip(key).Should().Contain(l => l.StartsWith("dotnet nuget push ", StringComparison.Ordinal));

        var npm = job["publish-npm"];
        npm.Should().Contain(l => l.StartsWith("id-token: write # trusted publishing proves this job's identity to npm", StringComparison.Ordinal));
        npm.Should().Contain("node-version: '24'");
        var upgrade = npm.IndexOf("run: npm install --global npm@11.17.0");
        upgrade.Should().BeGreaterThan(0);
        npm.FindIndex(l => l.StartsWith("npm publish ", StringComparison.Ordinal)).Should().BeGreaterThan(upgrade,
            "the npm that publishes is the one that can trade the OIDC token");
        npm.Should().NotContain(l => l.Contains("NODE_AUTH_TOKEN", StringComparison.Ordinal), "npm authenticates with the OIDC token alone");
    }

    /// <summary>ci.yml's jobs in the order the file names them, each with its trimmed lines.</summary>
    private static List<(string Name, List<string> Lines)> CiJobs() => Jobs("ci.yml");

    /// <summary>A workflow's jobs in the order the file names them, each with its trimmed lines; a comment names no job.</summary>
    private static List<(string Name, List<string> Lines)> Jobs(string workflow)
    {
        var jobs = new List<(string Name, List<string> Lines)>();
        foreach (var line in File.ReadAllLines(Path.Combine(WorkflowsDir, workflow)).SkipWhile(l => l != "jobs:").Skip(1))
        {
            if (line.Length > 2 && line.StartsWith("  ", StringComparison.Ordinal) && line[2] is not (' ' or '#') && line.EndsWith(':'))
                jobs.Add((line.Trim().TrimEnd(':'), new List<string>()));
            else if (jobs.Count > 0)
                jobs[^1].Lines.Add(line.Trim());
        }
        return jobs;
    }

    /// <summary>
    /// Provenance for every asset a user can download, including the checksum
    /// file the npm launcher verifies against. The action is pinned to a full
    /// commit SHA with the tag it was read from in a comment beside it, the way
    /// every other action in these workflows is, and the two permissions it
    /// needs are on that job and nowhere else.
    /// </summary>
    [Fact]
    public void TheReleaseWorkflow_AttestsEverySixArchivesAndTheChecksums_UnderJobScopedPermissions()
    {
        var lines = ReleaseLines();

        var uses = lines.Single(l => l.StartsWith("uses: actions/attest-build-provenance@", StringComparison.Ordinal));
        uses.Should().MatchRegex(@"^uses: actions/attest-build-provenance@[0-9a-f]{40} # v\d+\.\d+\.\d+$",
            "pinned to a commit, with the tag it came from readable beside it");

        var action = lines.IndexOf(uses);
        lines[action + 1].Should().Be("with:", "the action's inputs follow the action");
        var subject = lines.IndexOf("subject-path: |");
        subject.Should().Be(action + 2, "and the subjects it signs are the input it is given");
        lines.Skip(subject + 1).Take(3).Should().Equal(new[]
        {
            "./assets/doclens-*.zip",
            "./assets/doclens-*.tar.gz",
            "./assets/checksums.txt"
        }, "two win zips, four tar.gz archives, and the checksum file that names all six");

        var permissions = ReleaseJobPermissions();
        permissions.Should().Contain("id-token: write # attest-build-provenance signs with the workflow's OIDC token");
        permissions.Should().Contain("attestations: write # and records the attestation against this repository");

        var all = File.ReadAllLines(Path.Combine(WorkflowsDir, "release.yml")).ToList();
        var workflowPermissions = all.IndexOf("permissions:");
        all[workflowPermissions + 1].Should().Be("  contents: read",
            "the workflow's own permissions stay read-only; the two signing permissions are the job's");
    }

    /// <summary>The release job's `permissions:` block, trimmed, comments and all.</summary>
    private static List<string> ReleaseJobPermissions()
    {
        var lines = File.ReadAllLines(Path.Combine(WorkflowsDir, "release.yml")).ToList();
        var start = lines.FindIndex(l => l == "    permissions:");
        start.Should().BeGreaterThan(lines.IndexOf("  build-and-test:"),
            "the block belongs to the release job, not to the workflow above it");
        return lines.Skip(start + 1).TakeWhile(l => l.StartsWith("      ", StringComparison.Ordinal)
                && !l.TrimStart().StartsWith("- ", StringComparison.Ordinal))
            .Select(l => l.Trim())
            .ToList();
    }

    private static List<string> ReleaseLines() =>
        File.ReadAllLines(Path.Combine(WorkflowsDir, "release.yml")).Select(l => l.Trim()).ToList();

    /// <summary>
    /// Both lock files are LF. NuGet writes packages.lock.json with the platform's
    /// line ending, so a restore on Windows turns the committed file to CRLF and
    /// the next `dotnet format` / byte comparison sees a whole-file diff.
    /// </summary>
    [Fact]
    public void BothLockFiles_HoldNoCarriageReturn()
    {
        foreach (var lockFile in new[]
                 {
                     Path.Combine(TestCorpus.RepoRoot, "src", "packages.lock.json"),
                     Path.Combine(TestCorpus.RepoRoot, "tests", "DocLensMcp.Tests", "packages.lock.json")
                 })
        {
            File.Exists(lockFile).Should().BeTrue($"{lockFile} is committed");
            File.ReadAllBytes(lockFile).Count(b => b == (byte)'\r').Should().Be(0,
                $"{Path.GetFileName(lockFile)} under {Path.GetFileName(Path.GetDirectoryName(lockFile)!)} must be LF");
        }
    }

    /// <summary>
    /// The lock file holds a target per shipped RID, so the one locked restore
    /// the workflows run covers all six publishes. A RID added to the project
    /// without a regenerated lock file fails here rather than in a release.
    /// </summary>
    [Fact]
    public void TheLockFile_HoldsATargetForEveryShippedRuntimeIdentifier()
    {
        using var document = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "src", "packages.lock.json")));

        var targets = document.RootElement.GetProperty("dependencies").EnumerateObject()
            .Select(p => p.Name).ToList();

        // NuGet writes the RID targets sorted, whatever order the project names them in.
        targets.Should().Equal("net10.0", "net10.0/linux-arm64", "net10.0/linux-x64", "net10.0/osx-arm64",
            "net10.0/osx-x64", "net10.0/win-arm64", "net10.0/win-x64");
    }
}
