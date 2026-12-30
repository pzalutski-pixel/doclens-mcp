using System.Text.Json;
using System.Text.Json.Nodes;
using static System.FormattableString;

namespace DocLensMcp.Eval;

/// <summary>One configuration's baseline: the page size it was measured at, and each kind's quality metrics by name.</summary>
internal sealed record BaselineConfiguration(int PageSize, IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Kinds);

/// <summary>The configurations a baseline holds for one setup, by name.</summary>
internal sealed record BaselineSetup(PieceSetup Setup, IReadOnlyDictionary<string, BaselineConfiguration> Configurations);

/// <summary>
/// The quality a fixture's eval is held to, per way its pieces were cut and embedded, configuration and kind of search,
/// written as <c>{ "fixture", "setups": [ { "cut", "model", "configurations": { name: { "pageSize", "kinds": { kind:
/// { "recall@8", "recall@20", "mrr", "ndcg@10" } } } } } ] }</c>. One file holds a fixture's baseline without a model and
/// with one, and a run is compared with the setup that is its own. Latency and memory are the machine's, so a baseline
/// holds neither.
/// </summary>
internal sealed record EvalBaseline(string Fixture, IReadOnlyList<BaselineSetup> Setups)
{
    /// <summary>How far a metric may fall below its baseline before the eval fails, with no model.</summary>
    public const double Tolerance = 0.005;

    /// <summary>
    /// How far a metric over <paramref name="searches"/> may fall under <paramref name="setup"/>. Without a model a run is the
    /// same on every machine. A model's vectors differ in their last digits from one processor to another, which can move a
    /// piece past the edge of a page, so with one a metric may fall by as much as one search counts for.
    /// </summary>
    private static double Allowed(PieceSetup setup, int searches) =>
        setup.Model == null ? Tolerance : Math.Max(Tolerance, 1.0 / searches);

    /// <summary>Room for the rounding a written baseline carries, far below anything a metric can move by.</summary>
    private const double Rounding = 1e-9;

    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true, NewLine = "\n" };

    /// <summary>The baseline a report sets: its quality metrics, rounded as a report shows them.</summary>
    public static EvalBaseline Of(EvalReport report) =>
        new(report.Fixture, report.Configurations.GroupBy(c => c.Setup).Select(setup => new BaselineSetup(setup.Key,
            setup.ToDictionary(c => c.Name, c => new BaselineConfiguration(c.PageSize, c.Rows.ToDictionary(r => r.Kind,
                r => (IReadOnlyDictionary<string, double>)r.Score.Quality.ToDictionary(q => q.Name, q => Math.Round(q.Value, 4),
                    StringComparer.Ordinal), StringComparer.Ordinal)), StringComparer.Ordinal))).ToList());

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
        if (root?["setups"] is not JsonArray setups)
            throw new EvalStoppedException($"{where} holds no \"setups\" array, so it does not say how the pieces it was measured "
                + "with were cut; delete it and write it again with --write-baseline");
        var read = new List<BaselineSetup>();
        foreach (var node in setups)
        {
            if (Text(node?["cut"]) is not { } cut || node!["configurations"] is not JsonObject configurations)
                throw new EvalStoppedException($"{where}: setup {read.Count + 1} needs a \"cut\" text and a \"configurations\" object");
            var setup = new PieceSetup(cut, Text(node["model"]));
            if (read.Any(s => s.Setup == setup))
                throw new EvalStoppedException($"{where} holds two setups of {setup}");
            read.Add(new BaselineSetup(setup, Configurations(configurations, where)));
        }
        return new EvalBaseline(Text(root["fixture"]) ?? "", read);
    }

    private static Dictionary<string, BaselineConfiguration> Configurations(JsonObject configurations, string where)
    {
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
        return read;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// This baseline with every setup <paramref name="measured"/> holds in place of its own, and its other setups as they
    /// are, those without a model first, so runs of several setups write one file in one order.
    /// </summary>
    public EvalBaseline With(EvalBaseline measured) => new(measured.Fixture,
        Setups.Where(s => measured.Setups.All(m => m.Setup != s.Setup)).Concat(measured.Setups)
            .OrderBy(s => s.Setup.Model ?? "", StringComparer.Ordinal).ThenBy(s => s.Setup.Cut, StringComparer.Ordinal).ToList());

    public string ToJson()
    {
        var setups = new JsonArray();
        foreach (var (setup, held) in Setups)
        {
            var configurations = new JsonObject();
            foreach (var (name, configuration) in held)
            {
                var kinds = new JsonObject();
                foreach (var kind in QueryKinds.Rows.Where(configuration.Kinds.ContainsKey))
                    kinds[kind] = new JsonObject(
                        QualityMetrics.Names.Select(m => KeyValuePair.Create(m, (JsonNode?)configuration.Kinds[kind][m])));
                configurations[name] = new JsonObject { ["pageSize"] = configuration.PageSize, ["kinds"] = kinds };
            }
            setups.Add(new JsonObject { ["cut"] = setup.Cut, ["model"] = setup.Model, ["configurations"] = configurations });
        }
        return new JsonObject { ["fixture"] = Fixture, ["setups"] = setups }.ToJsonString(_indented) + "\n";
    }

    /// <summary>What this baseline holds for <paramref name="score"/>'s configuration measured over its own setup, or null.</summary>
    private BaselineConfiguration? Held(ConfigurationScore score) =>
        Setups.FirstOrDefault(s => s.Setup == score.Setup)?.Configurations.GetValueOrDefault(score.Name);

    /// <summary>
    /// Why <paramref name="report"/> cannot be compared with this baseline, or null when it can: a configuration it ran is
    /// held only for pieces cut or embedded another way, whose scores say nothing of this run's.
    /// </summary>
    public string? NotComparable(EvalReport report)
    {
        var others = report.Configurations.Where(c => Held(c) == null && Setups.Any(s => s.Configurations.ContainsKey(c.Name))).ToList();
        if (others.Count == 0)
            return null;
        var ran = others.GroupBy(c => c.Setup).Select(s => $"{string.Join(", ", s.Select(c => c.Name))} ran over pieces cut by {s.Key}");
        return $"{string.Join("; ", ran)}. The baseline was measured over pieces cut by "
            + $"{string.Join(", and by ", Setups.Select(s => s.Setup))}. Nothing was compared; --write-baseline adds this run's setup to the file";
    }

    /// <summary>
    /// The configurations both this baseline and <paramref name="report"/> hold for one setup, in the report's order: the
    /// ones compared. A configuration the run skipped or was not asked to run, or one the baseline does not hold, is not.
    /// </summary>
    public IReadOnlyList<string> ComparedIn(EvalReport report) =>
        report.Configurations.Where(c => Held(c) != null).Select(c => c.Name).ToList();

    /// <summary>
    /// Each quality metric of <paramref name="report"/> that fell further below this baseline than is
    /// <see cref="Allowed"/>, and each kind the baseline holds that the report does not, over the configurations
    /// both hold for one setup, one line each; empty when the report holds up. A configuration measured at another page
    /// size cannot be compared, which stops the eval.
    /// </summary>
    public IReadOnlyList<string> RegressionsIn(EvalReport report)
    {
        var regressions = new List<string>();
        foreach (var actual in report.Configurations)
        {
            if (Held(actual) is not { } expected)
                continue;
            var name = actual.Name;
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
                    if (floor - value > Allowed(actual.Setup, score.Searches) + Rounding)
                        regressions.Add(Invariant($"{name} {kind} {metric}: {value:F4}, baseline {floor:F4}"));
                }
            }
        }
        return regressions;
    }
}
