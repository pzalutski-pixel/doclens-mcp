using System.Text.Json;
using System.Text.Json.Nodes;
using static System.FormattableString;

namespace DocLensMcp.Eval;

/// <summary>
/// <c>doclens eval &lt;fixture-dir&gt; [--corpus &lt;folder&gt;] [--baseline &lt;file&gt;] [--write-baseline &lt;file&gt;]
/// [--configurations &lt;file&gt;] [--only &lt;name,...&gt;] [--data &lt;folder&gt;] [--json]</c>: scores each configuration, its
/// own and those a configurations file adds, or only those named, against the fixture's gold, prints one table per
/// configuration or one JSON object, and holds the run to a baseline over the configurations both hold. A configuration that
/// needs a model which is not there is skipped, saying why. Exits 0 when it passes, 1 when a quality metric fell below the
/// baseline, 2 when it could not run: bad arguments, gold that does not match its corpus, a fixture, baseline or
/// configurations file that cannot be read; and 3 when it ran over pieces cut or embedded another way than the baseline's,
/// which are not compared.
/// </summary>
internal sealed class EvalCommand
{
    /// <summary>
    /// The usage of the server and of <c>doclens eval</c>: printed after an eval command line that does not
    /// parse, and, joined with the models command's, for any command line doclens does not run.
    /// </summary>
    public const string Usage = "usage: doclens (an MCP server over stdio, configured by DOCLENS_* environment variables) | "
        + "doclens eval <fixture-dir> [--corpus <folder>] [--baseline <file>] [--write-baseline <file>] "
        + "[--configurations <file>] [--only <name,...>] [--data <folder>] [--json]";

    public const int Passed = 0;
    public const int Regressed = 1;
    public const int CannotRun = 2;
    public const int NotComparable = 3;

    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true, NewLine = "\n" };

    private readonly EvalRunner _runner;
    private readonly IReadOnlyList<EvalConfiguration> _configurations;
    private readonly Func<string, string?> _settings;

    /// <summary>
    /// Scores <paramref name="configurations"/> with <paramref name="runner"/>; a configurations file is read over
    /// <paramref name="settings"/>, the DOCLENS_* settings the runs are read from.
    /// </summary>
    public EvalCommand(EvalRunner runner, IReadOnlyList<EvalConfiguration> configurations, Func<string, string?> settings)
    {
        _runner = runner;
        _configurations = configurations;
        _settings = settings;
    }

    /// <summary>
    /// Runs the command <paramref name="args"/> state, the words after <c>eval</c>: the report on
    /// <paramref name="output"/>, and every problem, and with <c>--json</c> every other line, on <paramref name="error"/>.
    /// </summary>
    public async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var (arguments, problem) = EvalArguments.Parse(args);
        if (arguments == null)
        {
            await Line(error, $"doclens eval: {problem}");
            await Line(error, Usage);
            return CannotRun;
        }
        try
        {
            return await RunAsync(arguments, output, error, cancellationToken);
        }
        catch (EvalStoppedException ex)
        {
            await Line(error, $"doclens eval: {ex.Message}");
            return CannotRun;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Line(error, $"doclens eval: {ex.Message}");
            return CannotRun;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await Line(error, "doclens eval: cancelled");
            return CannotRun;
        }
    }

    private async Task<int> RunAsync(EvalArguments arguments, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var gold = GoldSet.Load(arguments.GoldPath);
        var corpus = Path.GetFullPath(arguments.CorpusPath);
        if (!Directory.Exists(corpus))
            throw new EvalStoppedException($"no corpus folder at {corpus}");
        // A baseline or configurations file that cannot be read stops the eval before it spends a run.
        var baseline = arguments.Baseline == null ? null : EvalBaseline.Read(arguments.Baseline);
        var written = arguments.WriteBaseline != null && File.Exists(arguments.WriteBaseline) ? EvalBaseline.Read(arguments.WriteBaseline) : null;
        var configurations = Selected(arguments);
        var data = arguments.Data == null ? null : Path.GetFullPath(arguments.Data);

        var scores = new List<ConfigurationScore>();
        var skipped = new List<SkippedConfiguration>();
        foreach (var configuration in configurations)
        {
            var outcome = await _runner.RunAsync(configuration, corpus, gold, data, cancellationToken);
            if (outcome.Run is { } run)
                scores.Add(ConfigurationScore.Of(run));
            else
                skipped.Add(new SkippedConfiguration(outcome.Name, outcome.Skipped!));
        }
        var report = new EvalReport(arguments.FixtureName, corpus, gold.Questions.Count, scores, skipped, data);
        var notComparable = baseline?.NotComparable(report);
        var regressions = notComparable == null ? baseline?.RegressionsIn(report) : null;

        // With --json the report is the one object on the output, and what the command says besides goes to the error stream.
        var notes = arguments.AsJson ? error : output;
        if (arguments.AsJson)
        {
            var json = report.ToJson();
            if (notComparable != null)
                json["baseline"] = new JsonObject { ["file"] = arguments.Baseline, ["notComparable"] = notComparable };
            else if (regressions != null)
                json["baseline"] = new JsonObject
                {
                    ["file"] = arguments.Baseline,
                    ["compared"] = new JsonArray(baseline!.ComparedIn(report).Select(n => (JsonNode)JsonValue.Create(n)).ToArray()),
                    ["regressions"] = new JsonArray(regressions.Select(r => (JsonNode)JsonValue.Create(r)).ToArray())
                };
            await Line(output, json.ToJsonString(_indented));
        }
        else
        {
            await output.WriteAsync(report.ToText());
            if (regressions != null)
                await output.WriteAsync(BaselineLines(arguments.Baseline!, baseline!.ComparedIn(report), regressions));
        }

        if (arguments.WriteBaseline != null)
        {
            // GetFullPath answers a rooted path, so it has a directory.
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(arguments.WriteBaseline))!);
            var measured = EvalBaseline.Of(report);
            await File.WriteAllTextAsync(arguments.WriteBaseline, (written ?? measured).With(measured).ToJson(), cancellationToken);
            await Line(notes, $"baseline written to {arguments.WriteBaseline}");
        }
        if (notComparable != null)
        {
            await Line(error, $"doclens eval: {arguments.Baseline}: {notComparable}");
            return NotComparable;
        }
        return regressions is { Count: > 0 } ? Regressed : Passed;
    }

    /// <summary>
    /// The configurations to run, in order: the command's own, then those of the configurations file, and of those only the
    /// ones <c>--only</c> names, every name it gives being one of them.
    /// </summary>
    private IReadOnlyList<EvalConfiguration> Selected(EvalArguments arguments)
    {
        var all = _configurations.ToList();
        if (arguments.Configurations != null)
            all.AddRange(EvalConfigurationFile.Read(arguments.Configurations, all.Select(c => c.Name).ToList(), _settings));
        if (arguments.Only == null)
            return all;
        var unknown = arguments.Only.Where(name => all.All(c => c.Name != name)).ToList();
        if (unknown.Count > 0)
            throw new EvalStoppedException($"--only names {string.Join(", ", unknown.Select(n => $"'{QuotedText.Of(n)}'"))}, "
                + $"not one of {string.Join(", ", all.Select(c => c.Name))}");
        return all.Where(c => arguments.Only.Contains(c.Name, StringComparer.Ordinal)).ToList();
    }

    /// <summary>One line, ended as every line the command writes is, with a line feed alone on every platform.</summary>
    private static Task Line(TextWriter writer, string text) => writer.WriteAsync(text + "\n");

    /// <summary>How far a metric may fall, as the command says it.</summary>
    private static readonly string _allowed = Invariant($"{EvalBaseline.Tolerance} (or one search, with a model)");

    private static string BaselineLines(string file, IReadOnlyList<string> compared, IReadOnlyList<string> regressions) =>
        compared.Count == 0
            ? $"\nbaseline {file}: no configuration run here is in it, so nothing was compared\n"
            : regressions.Count == 0
                ? $"\nbaseline {file}: held for {string.Join(", ", compared)}, every quality metric within {_allowed} of it\n"
                : Invariant($"\nbaseline {file}: {regressions.Count} below it by more than {_allowed}\n")
                    + string.Concat(regressions.Select(r => $"  {r}\n"));
}
