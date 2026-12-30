using System.Text.Json;

namespace DocLensMcp.Ingestion;

/// <summary>
/// The fields a source row keeps about a document beyond its sections: how many lines its file has, and what the
/// document states about itself in a Markdown front matter, its status, its date, and its other scalar fields.
/// </summary>
internal static class SourceFields
{
    private static readonly IReadOnlyDictionary<string, string> _none = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The status the document states about itself; null when it states none or could not be read.</summary>
    public static string? Status(StructuredDocument? document) => document?.Status;

    /// <summary>The date the document states about itself, as written; null when it states none or could not be read.</summary>
    public static string? Date(StructuredDocument? document) => document?.Date;

    /// <summary>How many lines the document's file has; null when it could not be read.</summary>
    public static int? Lines(StructuredDocument? document) => document?.FileLines;

    /// <summary>The document's other fields as the JSON object the source row stores; <c>{}</c> when it states none.</summary>
    public static string Metadata(StructuredDocument? document) => JsonSerializer.Serialize(document?.Metadata ?? _none);
}
