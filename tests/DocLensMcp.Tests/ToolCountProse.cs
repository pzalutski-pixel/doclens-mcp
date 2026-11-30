using System.Text.RegularExpressions;
using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// Holds the tool counts a page states in prose to the registry. Every number, in digits or words,
/// that counts tools ("5 tools", "Five MCP tools", "a 5-tool server", "all 5 of its tools") is
/// the published total, and every count of tools that only read ("4 of the 5 tools only read") is
/// the number declaring readOnlyHint. A heading such as "### Questions (3 tools)" counts the published
/// tools its table lists, and the groups together list every published tool once.
/// </summary>
internal static class ToolCountProse
{
    private static readonly string[] _words =
    {
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty"
    };

    /// <summary>A number as prose writes one: digits, or a word up to twenty in any case.</summary>
    private static readonly string _number = $@"(\d+|(?i:{string.Join("|", _words)}))";

    /// <summary>A heading that counts a group of tools, read against the table under it rather than the total.</summary>
    private const string GroupHeading = @"^#{1,6} ([^\n(]+?) \((\w+) tools?\)[ \t]*$";

    /// <summary>
    /// Every form that counts the tools there are: a number and "tools" with
    /// up to two words between that are no words of a phrase such as "one of
    /// the tools", in parentheses or not; "5-tool"; and "all 5 of its tools".
    /// </summary>
    private static readonly string[] _totals =
    {
        $@"\b{_number}(?: (?!(?:of|the|them|these|those|its|their|other|more|and|or)\b)[\w-]+){{0,2}} tools\b",
        $@"\b{_number}-tools?\b",
        $@"\ball {_number} of (?:its|the|doclens's) tools\b",
    };

    /// <summary>"Four of them only read", "4 of the 5 only read", "4 of the 5 tools only read", "4 of the 5 MCP tools only read".</summary>
    private static readonly string _reads = $@"\b{_number} of (?:the {_number}(?:(?: [\w-]+){{0,2}} tools)?|them) only read\b";

    public static void AssertMatchesTheRegistry(string page, string name)
    {
        var total = TestRegistry.Definitions.Count;
        var readOnly = TestRegistry.Definitions.Count(d => d.ReadOnly);
        page = page.Replace("\r\n", "\n", StringComparison.Ordinal);

        // A count in a group's heading is the group's, read below; every other count is the total.
        var prose = Regex.Replace(page, GroupHeading, "", RegexOptions.Multiline);
        var counts = _totals.SelectMany(pattern => Regex.Matches(prose, pattern)).Select(m => Number(m.Groups[1].Value)).OfType<int>().ToList();
        counts.Should().NotBeEmpty($"{name} states how many tools there are");
        counts.Should().OnlyContain(n => n == total, $"{name} counts the {total} tools the registry publishes");

        var reads = Regex.Matches(prose, _reads).ToList();
        reads.Should().NotBeEmpty($"{name} states how many tools only read");
        foreach (var match in reads)
        {
            Number(match.Groups[1].Value).Should().Be(readOnly, $"{name} counts the {readOnly} tools that declare readOnlyHint");
            if (match.Groups[2].Success)
                Number(match.Groups[2].Value).Should().Be(total, $"{name} counts them among the {total} tools");
        }

        AssertGroupsMatchTheRegistry(page, name);
    }

    /// <summary>
    /// Every heading that counts a group of tools counts the rows of the table
    /// under it, each row a published tool, and the groups list every
    /// published tool once. A page with no such heading has nothing to hold.
    /// </summary>
    private static void AssertGroupsMatchTheRegistry(string page, string name)
    {
        var groups = Regex.Matches(page, GroupHeading, RegexOptions.Multiline).ToList();
        if (groups.Count == 0)
            return;

        var published = TestRegistry.Definitions.Select(d => d.Name).ToList();
        var listed = new List<string>();
        foreach (var group in groups)
        {
            var start = group.Index + group.Length;
            var next = Regex.Match(page[start..], @"^#{1,6} ", RegexOptions.Multiline);
            var section = next.Success ? page.Substring(start, next.Index) : page[start..];
            var tools = Regex.Matches(section, @"^\| `([^`]+)` \|", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
            tools.Should().OnlyContain(t => published.Contains(t), $"{name}'s {group.Groups[1].Value} group lists tools the registry publishes");
            Number(group.Groups[2].Value).Should().Be(tools.Count, $"{name}'s {group.Groups[1].Value} heading counts the tools its table lists");
            listed.AddRange(tools);
        }
        listed.Should().BeEquivalentTo(published, $"{name}'s groups list every tool the registry publishes, each once");
    }

    /// <summary>A number written in digits or as a word up to twenty, or null when the word is no number.</summary>
    private static int? Number(string token) =>
        int.TryParse(token, out var digits) ? digits
        : Array.IndexOf(_words, token.ToLowerInvariant()) is var word and >= 0 ? word
        : null;
}
