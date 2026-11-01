using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// Renders the npm page's tool table from the published <c>tools/list</c> schemas, so the page never
/// lists a tool, an access mode or a purpose the server does not publish.
/// </summary>
internal static class ReadmeToolReference
{
    /// <summary>The markers around the compact table on the npm page.</summary>
    public const string CompactStartMarker = "<!-- npm-tools:start -->";
    public const string CompactEndMarker = "<!-- npm-tools:end -->";

    /// <summary>
    /// One row per tool with its access and purpose line, and no argument tables. A package page has
    /// no room for the full reference, and a hand-written list of tools drifts from the schemas.
    /// </summary>
    public static string RenderCompact(JObject toolsListResponse)
    {
        var text = new StringBuilder();
        text.Append(CompactStartMarker).Append("\n\n");
        text.Append("| Tool | Access | What it returns |\n");
        text.Append("|---|---|---|\n");
        foreach (var tool in toolsListResponse["result"]!["tools"]!)
        {
            var access = tool["annotations"]?["readOnlyHint"]?.Value<bool>() == true ? "Read" : "Write";
            text.Append(CultureInfo.InvariantCulture,
                $"| `{tool["name"]!.Value<string>()}` | {access} | {Cell(FirstSentence(tool["description"]!.Value<string>()!))} |\n");
        }
        text.Append('\n').Append(CompactEndMarker);
        return text.ToString();
    }

    /// <summary>The purpose line: everything up to the first sentence end.</summary>
    internal static string FirstSentence(string description)
    {
        var end = description.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? description : description[..(end + 1)];
    }

    /// <summary>A pipe inside a cell would end the column; Markdown escapes it.</summary>
    private static string Cell(string value) => value.Replace("|", @"\|", StringComparison.Ordinal);
}
