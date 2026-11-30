using System.Text.Json;

namespace DocLensMcp.Application;

/// <summary>The sources table stores a source's warnings as a JSON array; this reads it back.</summary>
internal static class SourceWarningsJson
{
    public static string[] Parse(string? json) =>
        json == null ? Array.Empty<string>() : JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>();
}
