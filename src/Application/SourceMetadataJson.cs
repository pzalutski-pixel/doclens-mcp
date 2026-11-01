using System.Text.Json;

namespace DocLensMcp.Application;

/// <summary>
/// The sources table stores the fields stated about a document — its front
/// matter's scalar keys — as a JSON object; this reads it back. A file that
/// states none stores <c>{}</c>, and an empty object is what an answer shows:
/// "this document states no fields" is a different statement from "this field
/// is missing".
/// </summary>
internal static class SourceMetadataJson
{
    public static IReadOnlyDictionary<string, string> Parse(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return _empty;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? _empty;
        }
        catch (JsonException)
        {
            // An index somebody edited by hand is not a reason to fail an answer.
            return _empty;
        }
    }

    private static readonly Dictionary<string, string> _empty = new(StringComparer.Ordinal);
}
