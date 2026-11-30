using System.Text.Json;
using System.Text.Json.Serialization;

namespace DocLensMcp.Contracts;

/// <summary>
/// The completeness block every successful answer carries. Computed per
/// response by the application's completeness policy, never assumed. A tool
/// that needs to add a reason or a page count derives a new block with
/// <c>with</c>; nothing edits an answer that has already been built.
/// </summary>
internal sealed record ResponseMetadata
{
    /// <summary>Whether this answer is complete; serialised as <c>complete</c> or <c>best_effort</c>.</summary>
    [JsonConverter(typeof(CompletenessWire))]
    public Completeness Completeness { get; init; } = Completeness.BestEffort;

    /// <summary>Exactly why the answer is best_effort; empty when complete.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = Array.Empty<string>();

    /// <summary>When the corpus was last verified against its sources (ISO 8601, UTC), or null if never.</summary>
    public string? VerifiedAt { get; init; }

    public int? TotalCount { get; init; }
    public int? Returned { get; init; }
    public string? NextCursor { get; init; }

    /// <summary>The answer's size, which the wire states as it writes the answer; null until then.</summary>
    [OmittedWhenNull]
    public AnswerSize? Size { get; init; }
}

/// <summary>
/// The verdict's two wire spellings, written and read through
/// <see cref="Enums.Wire(Completeness)"/> and <see cref="Enums.ParseCompleteness"/>:
/// the published shape is pinned here, in the contract, and not on the enum.
/// </summary>
internal sealed class CompletenessWire : JsonConverter<Completeness>
{
    public override Completeness Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Enums.ParseCompleteness(reader.GetString() ?? "");

    public override void Write(Utf8JsonWriter writer, Completeness value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Enums.Wire(value));
}
