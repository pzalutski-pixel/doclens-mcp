using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// This repository is published, so no tracked file may cite a document a reader cannot open, name
/// one of the owner's other projects, carry a personal identifier, name the coding assistant outside
/// the lines that tell a reader how to add the server to it, or leave a work marker behind. Each is a
/// class of text, so the scan is a pattern per class beside an allow-list of what may stay and where.
/// The scan reads this file too, so no banned word is spelled out here and no pattern's source text
/// matches itself.
/// </summary>
public sealed class RepositoryHygieneTests
{
    /// <summary>The section sign, written as an escape so this file carries none.</summary>
    private const string Section = "§";

    /// <summary>
    /// The only document a citation may point at is a public specification a
    /// reader can fetch, so a section sign is allowed on a line that names one
    /// and nowhere else.
    /// </summary>
    private const string PublicSpecification = "JSON-RPC";

    /// <summary>The one class of citation an allow-list can excuse, named so nothing else inherits the excuse.</summary>
    private const string NumberedSection = "cites a numbered section of an unnamed document";

    /// <summary>This file, which has to name what it scans for.</summary>
    private const string ThisFile = "tests/DocLensMcp.Tests/RepositoryHygieneTests.cs";

    /// <summary>The GitHub account this repository is published from.</summary>
    private const string Handle = "pzalutski-pixel";

    /// <summary>The copyright holder, as NOTICE and the packages spell it.</summary>
    private const string Owner = "Peter Zalutski";

    /// <summary>
    /// What may never appear, as (what it would be, pattern). Case is ignored,
    /// so the patterns are written in lower case; the work markers are matched
    /// in capitals only, since the same words in lower case are ordinary prose.
    /// </summary>
    private static readonly (string What, string Pattern)[] _banned =
    {
        // Any <word>lens, which is every other project the owner named that way,
        // without naming one: a word ending in doclens, in any casing and glued
        // to anything, is this project and is the single exception.
        ("names another project", @"(?<![a-z])(?![a-z]*doclens)[a-z]+lens"),
        // Written with look-around rather than \b so that the pattern's own
        // source text does not read as a word this scan would then report.
        ("names a group of projects", @"(?<![a-z])lens(?:es| family)(?![a-z])"),
        ("calls another project a relative", @"\bsiblings?\b"),
        ("cites a document that is not in this repository", @"\bthe brief\b|\bbrief\s*(?:" + Section + "|section\\b)"),
        (NumberedSection, Section + @"\s*[0-9]"),
        ("cites a decision by its number", @"\bdecisions?\s+(?:#\s*)?[0-9]"),
        // A path from the repository root into a decision log or a plan folder;
        // the same folders inside a corpus, after another directory, are content.
        ("points into a decision log or plan that is not published", @"(?<![\w./-])docs/(?:decisions|plans)(?![\w-])"),
        ("cites a review or a plan",
            @"\b(?:review|audit)\s+(?:findings?|items?|rounds?|notes?)\b|\bper\s+the\s+(?:review|audit|plan)\b"
            + @"|\b(?:plan|milestone)\s+(?:step\s+|item\s+|phase\s+)?#?m?[0-9]"),
        // A comment that opens with an item label such as a letter and a number.
        ("labels a comment with an item number", @"^\s*(?:#|//+|\*|<!--|;)\s*(?-i:[A-Z]{1,2}[0-9]{1,3}):\s"),
        ("leaves a work marker", @"(?-i:\b(?:TO[D]O|FIX[M]E|HA[C]K)\b)"),
        ("names the assistant's maker", @"(?<![a-z])anthrop[i]c(?![a-z])"),
        ("leaks a Windows user profile path", @"[a-z]:[\\/]users[\\/]"),
        // The per-user application data folder by its own name; LOCALAPPDATA, the
        // variable that stands for it on any machine, is not a path.
        ("leaks a Windows application data path", @"(?<![a-z])ap{2}data(?![a-z])"),
        // A home directory as Linux and macOS spell it, at the start of a path:
        // one inside a URL or after another directory is not a home. The
        // alternatives are written apart from their slashes, so this line
        // spells no such path itself.
        ("leaks a POSIX home path", @"(?<![\w.~/-])/(?:home|users)/[a-z0-9._-]+/"),
        ("leaks the owner's local account name", @"\bpzalu\b")
    };

    /// <summary>
    /// The files that may carry a section sign, each only on a line that names
    /// the specification the number belongs to. Locked by name so a new
    /// citation has to be looked at rather than inherited.
    /// </summary>
    private static readonly string[] _specificationCitations =
    {
        "src/Protocol/JsonRpcEnvelope.cs",
        "src/Protocol/JsonRpcResponses.cs",
        "src/Protocol/RequestId.cs",
        "src/Protocol/StdioTransport.cs",
        "tests/DocLensMcp.Tests/ArchitectureRuleTests.cs",
        "tests/DocLensMcp.Tests/Mcp/McpServerTests.cs",
        "tests/DocLensMcp.Tests/Mcp/ServerFailureTests.cs"
    };

    /// <summary>
    /// The domains an address may be spelt out at: those reserved for examples (RFC 2606) and their
    /// subdomains, so every address in the sources and the tests is a placeholder.
    /// </summary>
    private const string ExampleDomain = @"(?:^|\.)example\.(?:com|org)$";

    /// <summary>GitHub's no-reply domain, which package metadata may give as an author's address and nothing else may.</summary>
    private const string NoReplyDomain = "users.noreply.github.com";

    /// <summary>The package metadata: what the registries publish about doclens.</summary>
    private static readonly string[] _packageMetadata = { "npm/package.json", "server.json", "src/DocLensMcp.csproj" };

    /// <summary>
    /// The published identity: the account the release, the registry entry, the packages and the link from a new
    /// issue to the repository's discussions point at.
    /// </summary>
    private static readonly string[] _handleFiles =
    {
        ".github/ISSUE_TEMPLATE/config.yml",
        "CHANGELOG.md",
        "NOTICE",
        "README.md",
        "npm/README.md",
        "npm/bin/doclens-mcp.js",
        "npm/package.json",
        "server.json",
        "src/DocLensMcp.csproj",
        "tests/DocLensMcp.Tests/ManifestTests.cs",
        ThisFile
    };

    /// <summary>The copyright holder belongs in the licence notice and in the package metadata, nowhere else.</summary>
    private static readonly string[] _ownerFiles = { "NOTICE", "npm/package.json", "src/DocLensMcp.csproj" };

    /// <summary>The fields of those files that name the copyright holder: the author and the copyright line.</summary>
    private const string AuthorField = @"\b(?:authors?|copyright)\b";

    /// <summary>The coding assistant's name, written with a class so this file does not spell it.</summary>
    private const string Assistant = @"(?<![a-z])cl[a]ude(?![a-z])";

    /// <summary>The files that tell a reader how to add the server to a client.</summary>
    private static readonly string[] _clientSetupFiles = { "README.md", "npm/README.md" };

    /// <summary>A line that adds the server to the assistant's client: names the client, or runs its add command.</summary>
    private const string ClientSetup = @"\bcl[a]ude\s+code\b|^\s*cl[a]ude\s+mcp\s+add\b";

    /// <summary>What a line says to credit someone with the work, which a client setup line never does.</summary>
    private const string Credit = @"\b(?:generated|written|authored|assisted|created|made|built|powered)\s+(?:by|with|using)\b|\bco-authored\b";

    /// <summary>The .gitignore entry that keeps the assistant's local settings out of the repository, comment and pattern.</summary>
    private const string IgnoredSettings = @"^(?:# cl[a]ude code local settings|\.cl[a]ude/)$";

    /// <summary>
    /// The owner's private projects, each as the SHA-256 of its name in capitals with its separators taken
    /// out, so this file names none of them while the scan still finds one however it is cased or joined.
    /// </summary>
    private static readonly HashSet<string> _privateProjects = new(StringComparer.Ordinal)
    {
        "158bb26860d8511dadcd0b2818c77c0f467f777e4ad539c92f34e0d6b8ccdd2d",
        "e0a38ff9eb5e3f7aadfaaf322bbe059ab0c1302d94b250be0c202e236106ff96",
        "d1eb27427939c485328b953532a1c04cfc5d711e96e2cf37ca55626eda4d87dc",
        "fc3d1ef8a2c51598fb81710c89fc97822b9e943df1bc9e9dc32cd4e8a5649dab",
        "3a7b72288508269a91a5a33368a9e49c3e1de4262004e7e4d272432a2d289ce2"
    };

    /// <summary>The most words a private project's name is written in.</summary>
    private const int LongestName = 3;

    /// <summary>A name that is no one's project, standing in for the private ones in the tests of the scan.</summary>
    private static readonly HashSet<string> _decoyProject = new(StringComparer.Ordinal) { Hash("TALLOWMERE") };

    private const string AddressPattern = @"[a-z0-9._%+-]+@[a-z0-9.-]+\.[a-z]{2,}";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [Fact]
    public void NoTrackedFile_NamesAPrivateDocumentOrAnotherProject()
    {
        var files = TrackedTextFiles();
        files.Count.Should().BeGreaterThan(100, "the scan must reach the whole repository, not a handful of files");
        files.Should().Contain("README.md").And.Contain("src/Protocol/StdioTransport.cs")
            .And.Contain(ThisFile, "this file is scanned like any other, so it may not spell a banned word either");

        var offences = new List<string>();
        foreach (var relative in files)
        {
            var path = Path.Combine(TestCorpus.RepoRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                continue;

            var lines = File.ReadAllLines(path);
            for (var number = 1; number <= lines.Length; number++)
                offences.AddRange(Offences(relative, number, lines[number - 1], _privateProjects));
        }

        offences.Should().BeEmpty(
            "a published repository may not point at a document its readers cannot open, name the owner's other work, "
            + "carry a personal identifier, credit the assistant or keep a work marker; every offence:\n{0}",
            string.Join("\n", offences));
    }

    /// <summary>
    /// The scan finds a home directory spelt the POSIX way, as a Linux or a
    /// macOS machine writes it, and the owner's name in any casing. The lines
    /// are put together here, so this file spells neither.
    /// </summary>
    [Fact]
    public void TheScan_FindsAPosixHomePath_AndTheOwnerInAnyCasing()
    {
        var linux = "cloned into /" + "home" + "/someone/src/doclens";
        var mac = "see `/" + "Users" + "/someone/doclens/README.md`";
        var shouted = "written by " + Owner.ToUpperInvariant();

        Offences("notes.md", 1, linux, _privateProjects).Should().ContainSingle().Which.Should().Contain("home path");
        Offences("notes.md", 1, mac, _privateProjects).Should().ContainSingle().Which.Should().Contain("home path");
        Offences("notes.md", 1, shouted, _privateProjects).Should().ContainSingle().Which.Should().Contain("names the owner");
        Offences("notes.md", 1, "/usr/local/bin, https://api.example.com/users/someone/repos and src/home/x/", _privateProjects)
            .Should().BeEmpty("a system path and a path inside a URL or a relative path are no one's home directory");
    }

    /// <summary>
    /// Each rule finds a line planted to break it, in a file where the line is not allowed. The lines are
    /// put together here, so this file spells none of them, and a decoy name stands in for the private
    /// projects, so the test names none of those either.
    /// </summary>
    [Theory]
    [InlineData("src/Search.cs", "// " + "TO" + "DO: break ties by date", "leaves a work marker")]
    [InlineData("src/Search.cs", "// " + "FIX" + "ME once the index moves", "leaves a work marker")]
    [InlineData("src/Search.cs", "// " + "HA" + "CK: retry twice", "leaves a work marker")]
    [InlineData("src/Search.cs", "/// Ties break by date (deci" + "sion 0042).", "cites a decision by its number")]
    [InlineData("README.md", "See docs/" + "decisions/0004-names.md for the reasons.", "decision log or plan")]
    [InlineData("src/Search.cs", "// as docs/" + "plans/retrieval.md says", "decision log or plan")]
    [InlineData("src/Search.cs", "// moved here after the review " + "finding on ties", "cites a review or a plan")]
    [InlineData("src/Search.cs", "// plan " + "step 3: fuse the two lists", "cites a review or a plan")]
    [InlineData("src/Search.cs", "// as asked per " + "the review", "cites a review or a plan")]
    [InlineData(".github/workflows/ci.yml", "      # C" + "1: the publish settings live in the project", "labels a comment")]
    [InlineData("README.md", "Built on models from Anthrop" + "ic.", "names the assistant's maker")]
    [InlineData("tests/Paths.cs", "// models land in C:" + "\\Users\\someone\\doclens", "Windows user profile path")]
    [InlineData("tests/Paths.cs", "// models land in %USERPROFILE%\\App" + "Data\\Local\\doclens", "Windows application data path")]
    [InlineData("src/Program.cs", "// written with Cla" + "ude", "names the assistant")]
    [InlineData("README.md", "Generated with Cla" + "ude Code", "names the assistant")]
    [InlineData("CHANGELOG.md", "Co-Authored-By: Cla" + "ude", "names the assistant")]
    [InlineData(".gitignore", ".cla" + "ude/settings.json", "names the assistant")]
    [InlineData("src/Configuration/Log.cs", "// people paste \"me@" + "acme.com:token@site\"", "email address")]
    [InlineData("README.md", "Write to 1+someone@" + "users.noreply.github.com", "email address")]
    [InlineData("npm/package.json", "  \"description\": \"by " + Owner + "\",", "names the owner")]
    [InlineData("README.md", "Built beside Tallow-Mere.", "names a private project")]
    [InlineData("src/Search.cs", "// tallow_mere reads this index too", "names a private project")]
    [InlineData("src/Search.cs", "var tallowMere = 1;", "names a private project")]
    public void TheScan_FindsAPlantedViolation(string relative, string line, string offence) =>
        Offences(relative, 1, line, _decoyProject).Should().ContainSingle().Which.Should().Contain(offence);

    /// <summary>
    /// What the rules leave alone: the assistant named where a reader adds the server to its client and in
    /// the .gitignore entry for its settings, placeholder and package addresses, the owner in the author and
    /// copyright fields, and words that only look like a banned one.
    /// </summary>
    [Theory]
    [InlineData(".gitignore", ".cla" + "ude/")]
    [InlineData(".gitignore", "# Cla" + "ude Code local settings")]
    [InlineData("npm/README.md", "cla" + "ude mcp add doclens -e DOCLENS_CORPUS_PATH=/path/to/docs -- npx -y doclens-mcp")]
    [InlineData("README.md", "Add the server to your MCP client config (e.g. `.mcp.json` for Cla" + "ude Code), then restart it.")]
    [InlineData("src/Configuration/Log.cs", "// people paste \"me@" + "example.org:token@site\" into https://docs.example.com")]
    [InlineData("npm/package.json", "  \"author\": \"" + Owner + " <1+someone@" + "users.noreply.github.com>\",")]
    [InlineData("NOTICE", "Copyright 2026 " + Owner)]
    [InlineData("src/Ingestion/SyncDiff.cs", "/// The plan for one synchronization, which a hackathon todo list would not need.")]
    [InlineData("src/Storage/DataDirectory.cs", "var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);")]
    [InlineData("README.md", "The index lives under %LOCALAPPDATA%\\doclens.")]
    [InlineData("eval/fixtures/adr/gold.json", "services/billing/docs/" + "decisions/choose-a-datastore.md")]
    [InlineData("README.md", "`DOCLENS_RERANK_MODEL`: `bge-reranker-v2-m3`")]
    [InlineData("README.md", "Tallow and a mere are two words, and Tallowmeres is another.")]
    public void TheScan_LeavesAnAllowedLineAlone(string relative, string line) =>
        Offences(relative, 1, line, _decoyProject).Should().BeEmpty();

    /// <summary>The private projects are held as digests only: five of them, each a SHA-256 in hex.</summary>
    [Fact]
    public void ThePrivateProjects_AreHeldAsDigestsOnly() =>
        _privateProjects.Should().HaveCount(5).And.OnlyContain(digest => Regex.IsMatch(digest, "^[0-9a-f]{64}$"));

    /// <summary>
    /// What one line of one tracked file may not carry, each offence named with where it is;
    /// <paramref name="privateProjects"/> are the digests of the project names the line may not name.
    /// </summary>
    private static IEnumerable<string> Offences(string relative, int number, string line, IReadOnlySet<string> privateProjects)
    {
        foreach (var (what, pattern) in _banned)
        {
            if (Regex.IsMatch(line, pattern, Options) && !IsAllowedCitation(what, relative, line))
                yield return $"{relative}:{number} {what}: {line.Trim()}";
        }

        foreach (var address in Regex.Matches(line, AddressPattern, Options).Select(match => match.Value))
        {
            var domain = address[(address.LastIndexOf('@') + 1)..];
            var packageAuthor = string.Equals(domain, NoReplyDomain, StringComparison.OrdinalIgnoreCase)
                && _packageMetadata.Contains(relative, StringComparer.Ordinal);
            if (!Regex.IsMatch(domain, ExampleDomain, Options) && !packageAuthor)
                yield return $"{relative}:{number} carries an email address outside the example domains: {address}";
        }

        if (line.Contains(Handle, StringComparison.OrdinalIgnoreCase)
            && !_handleFiles.Contains(relative, StringComparer.Ordinal))
        {
            yield return $"{relative}:{number} names the owner's account outside the files that may";
        }

        if (line.Contains(Owner, StringComparison.OrdinalIgnoreCase) && !IsAuthorField(relative, line))
            yield return $"{relative}:{number} names the owner outside the author and copyright fields";

        if (Regex.IsMatch(line, Assistant, Options) && !IsClientSetup(relative, line))
            yield return $"{relative}:{number} names the assistant outside the client setup: {line.Trim()}";

        if (NamesAProject(line, privateProjects))
            yield return $"{relative}:{number} names a private project";
    }

    /// <summary>
    /// A section number is a citation a reader can follow only when the line
    /// says which specification it belongs to, and only the files already
    /// listed may carry one. Nothing else on that line is excused by it.
    /// </summary>
    private static bool IsAllowedCitation(string what, string relative, string line) =>
        string.Equals(what, NumberedSection, StringComparison.Ordinal)
        && line.Contains(PublicSpecification, StringComparison.Ordinal)
        && _specificationCitations.Contains(relative, StringComparer.Ordinal);

    /// <summary>The owner may be named on an author or copyright line of the licence notice or the package metadata, and here.</summary>
    private static bool IsAuthorField(string relative, string line) =>
        string.Equals(relative, ThisFile, StringComparison.Ordinal)
        || (_ownerFiles.Contains(relative, StringComparer.Ordinal) && Regex.IsMatch(line, AuthorField, Options));

    /// <summary>
    /// The assistant may be named by the .gitignore entry for its settings, and on a line of a README that
    /// adds the server to its client without crediting anyone with anything.
    /// </summary>
    private static bool IsClientSetup(string relative, string line) =>
        string.Equals(relative, ".gitignore", StringComparison.Ordinal)
            ? Regex.IsMatch(line.Trim(), IgnoredSettings, Options)
            : _clientSetupFiles.Contains(relative, StringComparer.Ordinal)
              && Regex.IsMatch(line, ClientSetup, Options)
              && !Regex.IsMatch(line, Credit, Options);

    /// <summary>
    /// Whether a run of one to <see cref="LongestName"/> words of <paramref name="line"/>, joined in capitals,
    /// hashes to one of <paramref name="projects"/>: a name is found whether it is spelt with hyphens,
    /// underscores, spaces or none.
    /// </summary>
    private static bool NamesAProject(string line, IReadOnlySet<string> projects)
    {
        var words = Regex.Matches(line, "[a-z0-9]+", Options).Select(match => match.Value.ToUpperInvariant()).ToList();
        for (var first = 0; first < words.Count; first++)
        {
            var joined = new StringBuilder();
            for (var next = first; next < Math.Min(words.Count, first + LongestName); next++)
            {
                joined.Append(words[next]);
                if (projects.Contains(Hash(joined.ToString())))
                    return true;
            }
        }
        return false;
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Every file that would be published, as a repository-relative path with forward slashes: what
    /// git tracks plus what is new and not ignored, so a file fails before it is committed. Without git
    /// on the path the tree is walked instead, minus the directories git never tracks, so the scan
    /// never quietly passes.
    /// </summary>
    private static IReadOnlyList<string> TrackedTextFiles() => ListedByGit() ?? Walked();

    private static IReadOnlyList<string>? ListedByGit()
    {
        try
        {
            // Output is read as git writes it and the wait is bounded, like every tool a test runs.
            var (exitCode, listing, _) = BoundedProcess.Run(new ProcessStartInfo("git", "ls-files --cached --others --exclude-standard")
            {
                WorkingDirectory = TestCorpus.RepoRoot
            });
            if (exitCode != 0)
                return null;

            var files = listing.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToList();
            return files.Count > 0 ? files : null;
        }
        catch (Win32Exception)
        {
            return null; // git is not on the path
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> Walked()
    {
        var excluded = new[] { "bin", "obj", "node_modules", ".git" };
        var root = TestCorpus.RepoRoot;
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(relative => !relative.Split('/').Any(segment => excluded.Contains(segment, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToList();
    }
}
