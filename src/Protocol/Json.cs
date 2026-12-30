using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace DocLensMcp.Protocol;

/// <summary>
/// The one serializer configuration for everything doclens writes: the JSON-RPC wire, the inner
/// tool envelope, and the in-process tests. camelCase, no indentation, explicit nulls (an agent
/// must be able to read `status: null` as "there is none"), and relaxed escaping so a nested
/// envelope costs two characters per quote rather than the default encoder's six-character Unicode
/// escape; the client re-parses the inner text and never renders it as HTML.
/// <see cref="AnswerStrings"/> bounds every string an answer carries, and <see cref="InlinedFields"/> writes what
/// answers share among each one's own fields.
/// </summary>
internal static class Json
{
    public static readonly JsonSerializerOptions WireOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new RequestId.Converter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AnswerStrings.Bound, InlinedFields.Write } }
    };
}
