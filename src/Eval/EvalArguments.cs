namespace DocLensMcp.Eval;

/// <summary>
/// What <c>doclens eval</c> was asked: the fixture directory, which holds <c>gold.json</c> and, unless
/// <see cref="Corpus"/> names another folder, the <c>corpus</c> folder the gold quotes; a baseline to hold
/// the run to and one to write; a file of further configurations to score; the names of the only
/// configurations to run, or null for all; the folder that keeps the runs' indexes and vectors, or null when
/// each run starts with none; and whether to answer with one JSON object instead of tables.
/// </summary>
internal sealed record EvalArguments(string FixtureDir, string? Corpus, string? Baseline, string? WriteBaseline,
    string? Configurations, IReadOnlyList<string>? Only, string? Data, bool AsJson)
{
    /// <summary>The gold questions of the fixture.</summary>
    public string GoldPath => Path.Combine(FixtureDir, "gold.json");

    /// <summary>The folder the gold's documents are in: the one named, or the fixture's own.</summary>
    public string CorpusPath => Corpus ?? Path.Combine(FixtureDir, "corpus");

    /// <summary>The fixture's name: its directory's.</summary>
    public string FixtureName => Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(FixtureDir)));

    /// <summary>The options that take a value after them, and what that value is.</summary>
    private static readonly Dictionary<string, string> _valueOptions = new(StringComparer.Ordinal)
    {
        ["--corpus"] = "a path",
        ["--baseline"] = "a path",
        ["--write-baseline"] = "a path",
        ["--configurations"] = "a path",
        ["--only"] = "a comma-separated list of configuration names",
        ["--data"] = "a path"
    };

    /// <summary>The arguments <paramref name="args"/> state, or why they state none.</summary>
    public static (EvalArguments? Arguments, string? Problem) Parse(IReadOnlyList<string> args)
    {
        string? fixture = null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var json = false;
        for (var i = 0; i < args.Count; i++)
        {
            var argument = args[i];
            if (argument == "--json")
            {
                json = true;
            }
            else if (_valueOptions.TryGetValue(argument, out var value))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return (null, $"{argument} needs {value} after it");
                if (!values.TryAdd(argument, args[++i]))
                    return (null, $"{argument} is given twice");
            }
            else if (argument.StartsWith("--", StringComparison.Ordinal))
            {
                return (null, $"unknown option {argument}");
            }
            else if (fixture != null)
            {
                return (null, $"one fixture directory, not two ({fixture}, {argument})");
            }
            else
            {
                fixture = argument;
            }
        }
        if (fixture == null)
            return (null, "no fixture directory");
        IReadOnlyList<string>? only = null;
        if (values.TryGetValue("--only", out var names))
        {
            only = names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)
                .ToList();
            if (only.Count == 0)
                return (null, "--only names no configuration");
        }
        return (new EvalArguments(fixture, values.GetValueOrDefault("--corpus"), values.GetValueOrDefault("--baseline"),
            values.GetValueOrDefault("--write-baseline"), values.GetValueOrDefault("--configurations"), only, values.GetValueOrDefault("--data"),
            json), null);
    }
}
