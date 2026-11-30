using System.Text.Json.Nodes;
using DocLensMcp.Contracts;

namespace DocLensMcp.Protocol;

/// <summary>
/// Decides which MCP era serves a request and what that era's envelope carries. A legacy client
/// opens with <c>initialize</c> and is served under the negotiated handshake revision; a modern
/// client carries <c>_meta["io.modelcontextprotocol/protocolVersion"]</c> on every request (or
/// probes with <c>server/discover</c>) and is served statelessly under 2026-07-28. Tool schemas
/// and dispatch are the same in both eras; only the envelope fields differ.
/// </summary>
internal sealed class SessionNegotiator
{
    public const string ModernProtocolVersion = "2026-07-28";

    // Handshake revisions, newest first. initialize echoes the client's
    // requested version when supported and otherwise answers with the newest.
    public static readonly string[] LegacyProtocolVersions =
        { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };

    public static readonly string[] SupportedProtocolVersions =
        new[] { ModernProtocolVersion }.Concat(LegacyProtocolVersions).ToArray();

    public const string MetaProtocolVersionKey = "io.modelcontextprotocol/protocolVersion";
    public const string MetaServerInfoKey = "io.modelcontextprotocol/serverInfo";
    public const int UnsupportedProtocolVersionCode = -32022;

    // tools/list freshness hint for modern clients. The tool surface is fixed
    // for the life of the process, so an hour is conservative.
    public const int ToolsListTtlMs = 3_600_000;

    /// <summary>The version on the wire; an assembly with no version reports 0.0.0 rather than nothing.</summary>
    public static string ServerVersion { get; } = ServerIdentity.Version ?? "0.0.0";

    private readonly DocLensConfig _config;

    public SessionNegotiator(DocLensConfig config)
    {
        _config = config;
    }

    /// <summary>The protocol version a modern request declares in <c>_meta</c>, or null for a legacy one.</summary>
    public static string? DeclaredProtocolVersion(JsonObject? paramsNode) =>
        paramsNode?["_meta"] is JsonObject meta &&
        meta[MetaProtocolVersionKey] is JsonValue value &&
        value.TryGetValue<string>(out var declared)
            ? declared
            : null;

    /// <summary>server/discover is modern by definition: a probe that has not yet learned the version.</summary>
    public static bool IsModern(string? declaredVersion, string method) =>
        declaredVersion != null || method == "server/discover";

    public JsonObject InitializeResult(JsonObject? requestParams)
    {
        string? requested = null;
        if (requestParams?["protocolVersion"] is JsonValue versionValue &&
            versionValue.TryGetValue<string>(out var versionString))
        {
            requested = versionString;
        }
        var negotiated = requested != null && LegacyProtocolVersions.Contains(requested)
            ? requested
            : LegacyProtocolVersions[0];

        return new JsonObject
        {
            ["protocolVersion"] = negotiated,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
            ["serverInfo"] = ServerInfo(),
            ["instructions"] = Instructions()
        };
    }

    public JsonObject DiscoverResult() => new()
    {
        ["supportedVersions"] = new JsonArray(SupportedProtocolVersions.Select(v => (JsonNode)v).ToArray()),
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["instructions"] = Instructions(),
        ["ttlMs"] = ToolsListTtlMs,
        ["cacheScope"] = "private"
    };

    /// <summary>The refusal a modern request naming any other revision gets: -32022 with what it may ask for.</summary>
    public static object UnsupportedProtocolVersion(RequestId? id, string requested) =>
        JsonRpcResponses.Error(id, UnsupportedProtocolVersionCode, "Unsupported protocol version",
            new { supported = SupportedProtocolVersions, requested });

    /// <summary>
    /// Adds the fields the modern era requires on every result: resultType and
    /// the server's identity in _meta; list results also carry the cache hints.
    /// </summary>
    public static JsonObject Modernize(JsonObject result, bool cacheable = false)
    {
        var node = new JsonObject { ["resultType"] = "complete" };
        foreach (var kv in result.ToList())
        {
            result.Remove(kv.Key);
            node[kv.Key] = kv.Value;
        }
        if (cacheable)
        {
            node["ttlMs"] = ToolsListTtlMs;
            node["cacheScope"] = "private";
        }
        node["_meta"] = new JsonObject { [MetaServerInfoKey] = ServerInfo() };
        return node;
    }

    public static JsonObject ServerInfo() => new()
    {
        ["name"] = ServerIdentity.Name,
        ["version"] = ServerVersion
    };

    // Stated once per session so the agent knows the active contract before
    // its first call: what to call first, and what sync mode is in force.
    public string Instructions()
    {
        var sync = _config.Sync == SyncMode.Manual
            ? "Sync mode is manual: answers reflect the last load_corpus; call load_corpus after editing sources."
            : "Sync mode is strict: every answer is verified against the sources at query time; nothing to reload after edits.";
        return "doclens finds what one corpus of documents says on a question, however it is worded, and returns the " +
               "passages as written, each cited by its key, heading and lines. " +
               "Call map first to see the documents and their headings. Use search to find the passages that answer a " +
               "question, and get to read a piece, a section, a whole document or a range of lines by the key map or " +
               "search gives. " +
               "Every answer states completeness (complete or best_effort) and why. " +
               sync;
    }
}
