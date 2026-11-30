using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// THIRD-PARTY-NOTICES.txt names every package the binary bundles, at the version the build locks,
/// with its licence, and ships wherever LICENSE and NOTICE do. It is read as a manifest, so adding a
/// runtime package or moving a version without updating the file fails here.
/// </summary>
public sealed class ThirdPartyNoticesTests
{
    private const string Notices = "THIRD-PARTY-NOTICES.txt";

    private static string Repo(params string[] parts) => Path.Combine(new[] { TestCorpus.RepoRoot }.Concat(parts).ToArray());

    /// <summary>Each package entry: a separator line, then its NuGet id and version.</summary>
    private static List<(string Id, string Version)> Listed(string notices) =>
        Regex.Matches(notices, @"^={80}\n([A-Za-z0-9_.]+) (\d+\.\d+\.\d+)\n", RegexOptions.Multiline, TimeSpan.FromSeconds(2))
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();

    [Fact]
    public void EveryPackageTheBinaryBundles_IsListedAtItsLockedVersion_WithItsLicence()
    {
        var notices = File.ReadAllText(Repo(Notices));
        var locked = JObject.Parse(File.ReadAllText(Repo("src", "packages.lock.json")))["dependencies"]!["net10.0"]!
            .Cast<JProperty>().Select(p => (p.Name, p.Value["resolved"]!.Value<string>()!)).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        var referenced = XDocument.Load(Repo("src", "DocLensMcp.csproj")).Descendants("PackageReference")
            .Select(r => (string)r.Attribute("Include")!).ToList();

        var listed = Listed(notices);
        listed.Should().Equal(locked, "every package the build locks for the binary is listed once, in order, at its version");
        referenced.Should().OnlyContain(id => listed.Any(p => p.Id == id), "every runtime PackageReference is among them");
        foreach (var (id, version) in listed)
            notices.Should().MatchRegex($@"{Regex.Escape(id)} {Regex.Escape(version)}\nhttps://\S+\nLicence: (MIT|BSD-2-Clause|Apache-2.0)\n\S");
        foreach (var licence in new[] { "MIT License", "BSD 2-Clause License", "Apache License" })
            notices.Should().Contain(licence, "each licence named is given in full");
    }

    /// <summary>
    /// Every model doclens can download is named with the repository it comes from and its licence, in the catalog's
    /// order, so a model added to the catalog or moved to another repository fails here until the notices say so.
    /// </summary>
    [Fact]
    public void EveryModelTheCatalogDownloads_IsListedWithItsRepositoryAndLicence()
    {
        var notices = File.ReadAllText(Repo(Notices));
        var listed = Regex.Matches(notices, @"^([a-z0-9.-]+), [^\n]+\n(https://huggingface\.co/\S+)\nLicence: (\S+)\n", RegexOptions.Multiline,
                TimeSpan.FromSeconds(2))
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)).ToList();

        listed.Should().Equal(ModelProfiles.All.Select(p => (p.Name, p.Url[..p.Url.IndexOf("/resolve/", StringComparison.Ordinal)], p.Licence)),
            "each catalog model, at the repository its pinned URL names, under the licence the catalog records");
    }

    /// <summary>The reading sees each entry's id and version, so a list missing a package, or holding another version, differs from the lock file's.</summary>
    [Fact]
    public void TheManifestReading_SeesAMissingPackageAndAMovedVersion()
    {
        var separator = new string('=', 80);
        var listed = Listed($"{separator}\nMarkdig 1.4.0\nhttps://x\n{separator}\nTomlyn 2.10.0\nhttps://y\n");

        listed.Should().Equal(("Markdig", "1.4.0"), ("Tomlyn", "2.10.0"));
    }

    /// <summary>The notices go wherever LICENSE and NOTICE go: the release archives, the npm tarball, the NuGet package.</summary>
    [Fact]
    public void TheNotices_ShipWhereverTheLicenceShips()
    {
        var release = File.ReadAllText(Repo(".github", "workflows", "release.yml"));
        var ci = File.ReadAllText(Repo(".github", "workflows", "ci.yml"));
        var package = JObject.Parse(File.ReadAllText(Repo("npm", "package.json")));
        var project = XDocument.Load(Repo("src", "DocLensMcp.csproj"));

        release.Should().Contain($"cp LICENSE NOTICE {Notices} \"publish/$RID/\"", "each release archive carries it");
        release.Should().Contain($"cp ../LICENSE ../NOTICE ../{Notices} .", "the published npm package carries it");
        ci.Should().Contain($"cp LICENSE NOTICE {Notices} npm/").And.Contain($"package/{Notices}", "CI packs it and requires it in the tarball");
        package["files"]!.Select(f => f.Value<string>()).Should().Contain(Notices);
        project.Descendants("None").Select(n => (string?)n.Attribute("Include")).Should().Contain($"../{Notices}", "the NuGet package carries it");
        File.ReadAllText(Repo(".gitignore")).Should().Contain($"npm/{Notices}", "the copy CI makes into npm/ is never committed");
    }
}
