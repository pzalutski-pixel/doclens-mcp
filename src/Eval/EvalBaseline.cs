using System.Text.Json;
using System.Text.Json.Nodes;
using static System.FormattableString;

namespace DocLensMcp.Eval;

/// <summary>One configuration's baseline: the page size it was measured at, and each kind's quality metrics by name.</summary>
internal sealed record BaselineConfiguration(int PageSize, IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Kinds);

/// <summary>
/// The quality a fixture's eval is held to, per configuration and kind of search, written as
/// <c>{ "fixture", "configurations": { name: { "pageSize", "kinds": { kind: { "recall@8", "recall@20", "mrr", "ndcg@10" } } } } }</c>.
/// Latency and memory are the machine's, so a baseline holds neither.
/// </summary>
internal sealed record EvalBaseline(string Fixture, IReadOnlyDictionary<string, BaselineConfiguration> Configurations)
{
    /// <summary>How far a metric may fall below its baseline before the eval fails.</summary>
    public const double Tolerance = 0.005;

    /// <summary>Room for the rounding a written baseline carries, far below anything a metric can move by.</summary>
    private const double Rounding = 1e-9;

    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true, NewLine = "\n" };

    /// <summary>The baseline a report sets: its quality metrics, rounded as a report shows them.</summary>
    public static EvalBaseline Of(EvalReport report) =>
        new(report.Fixture, report.Configurations.ToDictionary(c => c.Name,
            c => new BaselineConfiguration(c.PageSize, c.Rows.ToDictionary(r => r.Kind,
                r => (IReadOnlyDictionary<string, double>)r.Score.Quality.ToDictionary(q => q.Name, q => Math.Round(q.Value, 4),
                    StringComparer.Ordinal), StringComparer.Ordinal)), StringComparer.Ordinal));

    public static EvalBaseline Read(string path)
    {
        if (!File.Exists(path))
            throw new EvalStoppedException($"no baseline file at {path}");
        try
        {
            return Parse(JsonNode.Parse(File.ReadAllText(path)), path);
        }
        catch (JsonException ex)
        {
            throw new EvalStoppedException($"{path} is not JSON: {ex.Message}", ex);
        }
    }

    /// <summary>The baseline <paramref name="root"/> holds; <paramref name="where"/> names it in every complaint.</summary>
    public static EvalBaseline Parse(JsonNode? root, string where)
    {
        if (root?["configurations"] is not JsonObject configurations)
            throw new EvalStoppedException($"{where} holds no \"configurations\" object");
        var read = new Dictionary<string, BaselineConfiguration>(StringComparer.Ordinal);
        foreach (var (name, node) in configurations)
        {
            var at = $"{where}: configuration '{name}'";
            if (node?["pageSize"] is not JsonValue size || !size.TryGetValue<int>(out var pageSize) || node["kinds"] is not JsonObject kinds)
                throw new EvalStoppedException($"{at} needs a \"pageSize\" number and a \"kinds\" object");
            var metrics = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal);
            foreach (var (kind, values) in kinds)
            {
                if (!QueryKinds.Rows.Contains(kind, StringComparer.Ordinal))
                    throw new EvalStoppedException($"{at}: kind '{kind}' is not one of {string.Join(", ", QueryKinds.Rows)}");
                metrics[kind] = QualityMetrics.Names.ToDictionary(metric => metric, metric =>
                    values?[metric] is JsonValue value && value.TryGetValue<double>(out var number)
                        ? number
                        : throw new EvalStoppedException($"{at}, kind '{kind}': no \"{metric}\" number"), StringComparer.Ordinal);
            }
            read[name] = new BaselineConfiguration(pageSize, metrics);
        }
        var fixture = root["fixture"] is JsonValue f && f.TryGetValue<string>(out var s) ? s : "";
        return new EvalBaseline(fixture, read);
    }

    public string ToJson()
    {
        var configurations = new JsonObject();
        foreach (var (name, configuration) in Configurations)
        {
            var kinds = new JsonObject();
            foreach (var kind in QueryKinds.Rows.Where(configuration.Kinds.ContainsKey))
                kinds[kind] = new JsonObject(
                    QualityMetrics.Names.Select(m => KeyValuePair.Create(m, (JsonNode?)configuration.Kinds[kind][m])));
            configurations[name] = new JsonObject { ["pageSize"] = configuration.PageSize, ["kinds"] = kinds };
        }
        return new JsonObject { ["fixture"] = Fixture, ["configurations"] = configurations }.ToJsonString(_indented) + "\n";
    }

    /// <summary>
    /// The configurations both this baseline and <paramref name="report"/> hold, in the report's order: the ones compared.
    /// A configuration the run skipped or was not asked to run, or one the baseline does not hold, is not.
    /// </summary>
    public IReadOnlyList<string> ComparedIn(EvalReport report) =>
        report.Configurations.Select(c => c.Name).Where(Configurations.ContainsKey).ToList();

    /// <summary>
    /// Each quality metric of <paramref name="report"/> that fell below this baseline by more than
    /// <see cref="Tolerance"/>, and each kind the baseline holds that the report does not, over the configurations
    /// both hold, one line each; empty when the report holds up. A configuration measured at another page size
    /// cannot be compared, which stops the eval.
    /// </summary>
    public IReadOnlyList<string> RegressionsIn(EvalReport report)
    {
        var regressions = new List<string>();
        foreach (var (name, expected) in Configurations)
        {
            if (report.Configurations.FirstOrDefault(c => c.Name == name) is not { } actual)
                continue;
            if (actual.PageSize != expected.PageSize)
                throw new EvalStoppedException($"{name} was measured at page size {expected.PageSize} for the baseline and at "
                    + $"{actual.PageSize} now (DOCLENS_MAX_RESULTS); write the baseline again to compare at this page size");
            foreach (var kind in QueryKinds.Rows.Where(expected.Kinds.ContainsKey))
            {
                if (!actual.Kinds.TryGetValue(kind, out var score))
                {
                    regressions.Add($"{name} {kind}: in the baseline, no such searches now");
                    continue;
                }
                foreach (var (metric, value) in score.Quality)
                {
                    var floor = expected.Kinds[kind][metric];
                    if (floor - value > Tolerance + Rounding)
                        regressions.Add(Invariant($"{name} {kind} {metric}: {value:F4}, baseline {floor:F4}"));
                }
            }
        }
        return regressions;
    }
}
