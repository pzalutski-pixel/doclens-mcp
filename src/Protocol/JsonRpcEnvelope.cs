using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DocLensMcp.Protocol;

/// <summary>
/// One request line as JSON-RPC 2.0 defines it. <see cref="IsNotification"/>
/// applies JSON-RPC 2.0 §4.3: a request with no <c>id</c>, here also one whose
/// <c>id</c> is null, is a notification and gets no response, not even an error.
/// </summary>
internal sealed record JsonRpcRequest(RequestId? Id, bool HasId, string? Method, JsonObject? Params)
{
    public bool IsNotification => !HasId;
}

/// <summary>
/// A member a request line writes twice: its path from the envelope, whether it is inside
/// <c>params</c>, the request's id when it can be read, and whether the envelope carries an id at all.
/// </summary>
internal sealed record DuplicateMember(string Path, bool InParams, RequestId? Id, bool HasId);

/// <summary>
/// Reads a raw stdin line into a <see cref="JsonRpcRequest"/>. Everything past the envelope, such
/// as which protocol era serves the request and which tool it names, is left to the negotiator and
/// the dispatcher.
/// </summary>
internal static class JsonRpcEnvelope
{
    /// <summary>
    /// The request object, or null with the deserializer's complaint in
    /// <paramref name="parseError"/> (null there means the line parsed to JSON
    /// null, which carries no complaint to report).
    /// </summary>
    public static JsonObject? ReadObject(string line, out string? parseError)
    {
        parseError = null;
        // Windows PowerShell 5.1 prefixes piped input with a UTF-8 BOM; a BOM is
        // not JSON, so strip it rather than fail the first request of a session.
        try
        {
            return JsonSerializer.Deserialize<JsonObject>(line.TrimStart('\uFEFF'));
        }
        catch (JsonException ex)
        {
            parseError = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// The envelope fields. False when <c>id</c> is present but is neither a
    /// string nor a number, which is an Invalid Request rather than a request
    /// whose id can be echoed back.
    /// </summary>
    public static bool TryReadRequest(JsonObject json, out JsonRpcRequest request)
    {
        request = new JsonRpcRequest(null, false, null, null);
        var hasId = json.ContainsKey("id") && json["id"] != null;
        RequestId? id;
        try
        {
            // The key is present and non-null, so the node is too.
            id = hasId ? JsonSerializer.Deserialize<RequestId>(json["id"]!, Json.WireOptions) : null;
        }
        catch (JsonException)
        {
            return false;
        }

        string? method = null;
        if (json["method"] is JsonValue methodValue)
            methodValue.TryGetValue<string>(out method);
        request = new JsonRpcRequest(id, hasId, method, json["params"] as JsonObject);
        return true;
    }

    /// <summary>
    /// The first member written twice in a request line that parsed as an object, or null. The line
    /// is scanned as tokens before any member is read, because a duplicated member has no single
    /// value. The id is read only when every non-null <c>id</c> is the same, since two that differ
    /// name no one request.
    /// </summary>
    public static DuplicateMember? FindDuplicate(string line)
    {
        var text = line.TrimStart('\uFEFF');
        string? found;
        try
        {
            found = FirstWrittenTwice(Encoding.UTF8.GetBytes(text));
        }
        catch (JsonException)
        {
            return null;
        }
        if (found == null)
            return null;
        using var document = JsonDocument.Parse(text);
        var ids = document.RootElement.EnumerateObject()
            .Where(p => p.Name == "id" && p.Value.ValueKind != JsonValueKind.Null).Select(p => p.Value).ToList();
        var id = ids.Count > 0 && ids.All(i => i.GetRawText() == ids[0].GetRawText()) ? Readable(ids[0]) : null;
        return new DuplicateMember(found, found.StartsWith("params.", StringComparison.Ordinal), id, ids.Count > 0);
    }

    /// <summary>The path of the first member an object holds twice — names joined by dots, array elements by index — or null.</summary>
    private static string? FirstWrittenTwice(byte[] utf8)
    {
        var reader = new Utf8JsonReader(utf8);
        var open = new List<Container>();
        while (reader.Read())
        {
            var token = reader.TokenType;
            if (token is JsonTokenType.EndObject or JsonTokenType.EndArray)
            {
                open.RemoveAt(open.Count - 1);
                continue;
            }
            if (token == JsonTokenType.PropertyName)
            {
                var inside = open[^1];
                inside.Name = reader.GetString()!;
                if (!inside.Names!.Add(inside.Name))
                    return string.Concat(open.Select((c, i) => c.Names == null ? $"[{c.Index}]" : (i == 0 ? "" : ".") + c.Name));
                continue;
            }
            // A value or a container: in an array, it is the next element.
            if (open.Count > 0 && open[^1].Names == null)
                open[^1].Index++;
            if (token is JsonTokenType.StartObject or JsonTokenType.StartArray)
                open.Add(new Container(token == JsonTokenType.StartObject));
        }
        return null;
    }

    /// <summary>An id a response can echo: a string or a number JSON-RPC allows, or null for anything else.</summary>
    private static RequestId? Readable(JsonElement id)
    {
        try
        {
            return id.ValueKind is JsonValueKind.String or JsonValueKind.Number ? id.Deserialize<RequestId>(Json.WireOptions) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>An object or an array the reader is inside: an object's names and the member it is at, an array's element.</summary>
    private sealed class Container
    {
        public Container(bool isObject) => Names = isObject ? new HashSet<string>(StringComparer.Ordinal) : null;

        /// <summary>Every name the object has written so far; null for an array.</summary>
        public HashSet<string>? Names { get; }

        public string Name { get; set; } = "";

        public int Index { get; set; } = -1;
    }
}
