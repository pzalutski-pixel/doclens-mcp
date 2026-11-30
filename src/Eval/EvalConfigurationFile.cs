using System.Text.Json;
using System.Text.Json.Nodes;

namespace DocLensMcp.Eval;

/// <summary>
/// The further configurations <c>doclens eval --configurations &lt;file&gt;</c> scores after its own, so models and weights
/// are measured without a change to the code:
/// <c>{ "configurations": [ { "name": "nomic", "settings": { "DOCLENS_EMBED_MODEL": "nomic-embed-text-v1.5" } } ] }</c>.
/// Each sets DOCLENS_* settings, as strings, in place of the ones the eval runs under: any setting doclens reads but the
/// corpus path and the data directory, which every run sets for itself. A name is new, and at most <see cref="MaxName"/>
/// letters, digits and <c>-_+.</c>; a value that draws a warning stops the eval, since a run would measure the fallback.
/// </summary>
internal static class EvalConfigurationFile
{
    /// <summary>The longest name a configuration may have.</summary>
    public const int MaxName = 64;

    /// <summary>The settings each run sets for itself.</summary>
    private static readonly string[] _runsOwn = { "DOCLENS_CORPUS_PATH", "DOCLENS_DATA_DIR" };

    /// <summary>
    /// The configurations <paramref name="path"/> holds, in its order, none named as one of <paramref name="taken"/>, each
    /// checked by reading it over <paramref name="settings"/>.
    /// </summary>
    public static IReadOnlyList<EvalConfiguration> Read(string path, IReadOnlyCollection<string> taken, Func<string, string?> settings)
    {
        if (!File.Exists(path))
            throw new EvalStoppedException($"no configurations file at {path}");
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            throw new EvalStoppedException($"{path} is not JSON: {ex.Message}", ex);
        }
        if (root?["configurations"] is not JsonArray entries)
            throw Stop("holds no \"configurations\" array");

        var names = new HashSet<string>(taken, StringComparer.Ordinal);
        var warnedAlready = DocLensConfig.Read(settings).ConfigWarnings;
        var read = new List<EvalConfiguration>();
        foreach (var entry in entries)
        {
            if (entry?["name"] is not JsonValue named || !named.TryGetValue<string>(out var name) || !IsName(name))
                throw Stop($"has a configuration whose \"name\" is not 1 to {MaxName} letters, digits and -_+.");
            if (!names.Add(name))
                throw Stop($"names '{name}' as one configuration and another");
            if (entry["settings"] is not JsonObject given)
                throw Stop($"configuration '{name}' needs a \"settings\" object");
            var own = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (setting, value) in given)
            {
                if (!EnvironmentConfig.Names.Contains(setting, StringComparer.Ordinal)
                    || _runsOwn.Contains(setting, StringComparer.Ordinal))
                    throw Stop($"configuration '{name}' sets '{QuotedText.Of(setting)}', which is not a setting it may set");
                if (value is not JsonValue text || !text.TryGetValue<string>(out var written))
                    throw Stop($"configuration '{name}' gives {setting} a value that is not a string");
                own[setting] = written;
            }
            var configuration = new EvalConfiguration(name, own, config => config);
            var warned = configuration.Read(settings).ConfigWarnings.Except(warnedAlready, StringComparer.Ordinal).ToList();
            if (warned.Count > 0)
                throw Stop($"configuration '{name}': {string.Join("; ", warned)}");
            read.Add(configuration);
        }
        return read;

        EvalStoppedException Stop(string problem) => new($"{path} {problem}");
    }

    private static bool IsName(string name) =>
        name.Length is > 0 and <= MaxName && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+' or '.');
}
