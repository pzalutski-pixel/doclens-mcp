using System.Text.Json;
using System.Text.Json.Serialization;

namespace DocLensMcp.Contracts;

// The two tool-response envelope shapes. Property names are lowercase on
// purpose so every serializer emits the same top-level keys with no naming
// policy involved: success / data / meta / suggestedNextTools, or
// success / error. Both the wire and the in-process tests serialize with
// Json.WireOptions (camelCase), so nested casing never differs by path.
internal sealed record ToolSuccessResponse(
    bool success,
    object data,
    ResponseMetadata meta,
    string[]? suggestedNextTools);

internal sealed record ToolErrorResponse(bool success, DocLensError error);

/// <summary>
/// What every tool returns: the success envelope or the error envelope, and
/// nothing else. It serializes as the envelope itself, so the wire shape is
/// exactly the two records above.
/// </summary>
[JsonConverter(typeof(ToolResultConverter))]
internal sealed class ToolResult
{
    private ToolResult(bool success, object envelope, object? data, ResponseMetadata? meta, DocLensError? error)
    {
        Success = success;
        Envelope = envelope;
        Data = data;
        Meta = meta;
        Error = error;
    }

    public bool Success { get; }

    /// <summary>The answer body when <see cref="Success"/> is true; null otherwise.</summary>
    public object? Data { get; }

    /// <summary>The completeness block when <see cref="Success"/> is true; null otherwise.</summary>
    public ResponseMetadata? Meta { get; }

    /// <summary>The error when <see cref="Success"/> is false; null otherwise.</summary>
    public DocLensError? Error { get; }

    internal object Envelope { get; }

    public static ToolResult Ok(object data, ResponseMetadata meta, params string[] suggestedNextTools) =>
        new(true, new ToolSuccessResponse(true, data, meta, suggestedNextTools.Length > 0 ? suggestedNextTools : null),
            data, meta, null);

    /// <summary>This answer with its size stated in its completeness block; an error, which has none, as it is.</summary>
    public ToolResult Sized(int tokens)
    {
        if (Envelope is not ToolSuccessResponse success)
            return this;
        var meta = success.meta with { Size = new AnswerSize(tokens) };
        return new(true, success with { meta = meta }, Data, meta, null);
    }

    public static ToolResult Fail(string code, string message, string? hint = null) =>
        FromError(new DocLensError { Code = code, Message = message, Hint = hint });

    public static ToolResult FromError(DocLensError error) => new(false, new ToolErrorResponse(false, error), null, null, error);
}

/// <summary>Writes a ToolResult as its envelope, so the type adds no wrapper of its own.</summary>
internal sealed class ToolResultConverter : JsonConverter<ToolResult>
{
    public override ToolResult Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("Tool envelopes are written, never read back.");

    public override void Write(Utf8JsonWriter writer, ToolResult value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value.Envelope, options);
}
