using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using FluentAssertions;

namespace DocLensMcp.Tests;

// The same source builds the same identity. A build's identity is its version and the id of the
// module its compiler produced, and a compiler that writes the checkout's own directory into that
// module makes the same commit built in two directories two builds, each discarding the other's
// index. Every build is deterministic and maps the checkout's directory to one fixed path, so
// where a commit is built does not change what it is.
public sealed class BuildIdentityTests
{
    private static XDocument Project(params string[] path) => XDocument.Load(Path.Combine([TestCorpus.RepoRoot, .. path]));

    /// <summary>
    /// The shared props say it for every project and every configuration: no
    /// condition on either property, and no project file says otherwise.
    /// </summary>
    [Fact]
    public void EveryBuild_IsDeterministic_AndMapsTheCheckoutsDirectoryAway()
    {
        var props = Project("Directory.Build.props");
        var unconditioned = props.Root!.Elements("PropertyGroup").Where(g => g.Attribute("Condition") == null)
            .SelectMany(g => g.Elements()).Where(e => e.Attribute("Condition") == null).ToList();

        unconditioned.Where(e => e.Name.LocalName == "Deterministic").Select(e => e.Value).Should().Equal("true");
        unconditioned.Where(e => e.Name.LocalName == "PathMap").Select(e => e.Value).Should().Equal("$(MSBuildThisFileDirectory)=/_/");
        foreach (var project in new[] { Project("src", "DocLensMcp.csproj"), Project("tests", "DocLensMcp.Tests", "DocLensMcp.Tests.csproj") })
        {
            project.Descendants().Select(e => e.Name.LocalName).Should().NotContain(new[] { "Deterministic", "PathMap" },
                "a project that set either would build an identity of its own");
        }
    }

    /// <summary>
    /// What the setting does, read from the module the suite runs against: the
    /// debug record the compiler wrote names the symbols under the mapped path,
    /// never the directory this checkout happens to be in.
    /// </summary>
    [Fact]
    public void TheModuleTheSuiteRuns_NamesNoDirectoryOfThisCheckout()
    {
        using var reader = new PEReader(File.OpenRead(typeof(BuildIdentity).Assembly.Location));
        var codeView = reader.ReadDebugDirectory().Single(d => d.Type == DebugDirectoryEntryType.CodeView);

        var pdb = reader.ReadCodeViewDebugDirectoryData(codeView).Path;

        pdb.Should().StartWith("/_/");
        pdb.Should().NotContain(TestCorpus.RepoRoot.Replace('\\', '/').TrimEnd('/'));
    }
}
