using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// <see cref="ToolCountProse"/> reads every form a page counts its tools in:
/// each form, planted in a page that is otherwise right, with a count the
/// registry does not hold, fails the page; the same form with the registry's
/// count passes it. A form the reader cannot see would pass with any number.
/// </summary>
public sealed class ToolCountProseTests
{
    private static readonly int _total = TestRegistry.Definitions.Count;
    private static readonly int _readOnly = TestRegistry.Definitions.Count(d => d.ReadOnly);

    /// <summary>A page that states both counts rightly and in the plainest form.</summary>
    private static string Page(string planted) => $"# doclens\n\nAn MCP server providing {_total} tools. {_readOnly} of them only read.\n\n{planted}\n";

    /// <summary>Each form, with {T} for the total it states and {R} for the tools it says only read.</summary>
    public static TheoryData<string> Forms => new()
    {
        "It serves {T} tools.",
        "It serves {T} MCP tools.",
        "It serves {T} doclens MCP tools.",
        "A server ({T} tools) over stdio.",
        "A {T}-tool server.",
        "It answers with all {T} of its tools.",
        "{R} of the {T} tools only read.",
        "{R} of the {T} MCP tools only read.",
        "{R} of them only read.",
    };

    private static string Stated(string form, int total, int readOnly) =>
        form.Replace("{T}", total.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{R}", readOnly.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(Forms))]
    public void EachForm_WithTheRegistrysCounts_Passes(string form)
    {
        var page = Page(Stated(form, _total, _readOnly));

        var read = () => ToolCountProse.AssertMatchesTheRegistry(page, "the planted page");

        read.Should().NotThrow();
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void EachForm_WithAnotherCount_FailsThePage(string form)
    {
        var page = form.Contains("{T}", StringComparison.Ordinal) && !form.Contains("{R}", StringComparison.Ordinal)
            ? Page(Stated(form, _total + 1, _readOnly))
            : Page(Stated(form, _total, _readOnly + 1));

        var read = () => ToolCountProse.AssertMatchesTheRegistry(page, "the planted page");

        read.Should().Throw<Exception>($"'{form}' counts the tools, and the page states a count the registry does not hold: {page}");
    }

    /// <summary>A total stated in the reads form is read as a total too: "4 of the 6 tools only read" miscounts the tools.</summary>
    [Fact]
    public void TheTotalInTheReadsForm_IsHeldToTheRegistry()
    {
        var page = Page(Stated("{R} of the {T} tools only read.", _total + 1, _readOnly));

        var read = () => ToolCountProse.AssertMatchesTheRegistry(page, "the planted page");

        read.Should().Throw<Exception>();
    }

    /// <summary>A heading that counts a group is the group's count, never the total, so "(4 tools)" on one is no miscount.</summary>
    [Fact]
    public void AGroupHeadingsCount_IsNotReadAsTheTotal()
    {
        static string Group(string name, IEnumerable<ToolDefinition> tools) =>
            $"### {name} ({tools.Count()} tools)\n\n| Tool | What |\n|---|---|\n" + string.Join("\n", tools.Select(d => $"| `{d.Name}` | x |")) + "\n\n";
        var page = Page(Group("Reads", TestRegistry.Definitions.Where(d => d.ReadOnly)) + Group("Writes", TestRegistry.Definitions.Where(d => !d.ReadOnly)));

        var read = () => ToolCountProse.AssertMatchesTheRegistry(page, "the planted page");

        read.Should().NotThrow();
    }
}
