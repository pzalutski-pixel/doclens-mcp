using System.Globalization;

namespace DocLensMcp.Configuration;

/// <summary>
/// The ranked lists a search merges and the weight each carries in the merge: <see cref="Keyword"/>, keyword search over
/// the words as written; <see cref="Fuzzy"/>, the same search with each word the corpus does not hold replaced by the
/// corpus words nearest it; and <see cref="Vector"/>, the pieces nearest the question by the embedding model's vectors.
/// A list of weight 0 is not run. DOCLENS_SEARCH_WEIGHTS sets them, as <see cref="Text"/> writes them.
/// </summary>
internal sealed record SearchWeights(double Keyword, double Fuzzy, double Vector)
{
    /// <summary>Every list, of equal weight.</summary>
    public static SearchWeights Default { get; } = new(1.0, 1.0, 1.0);

    /// <summary>The names of the lists, in the order <see cref="Text"/> writes them.</summary>
    public static IReadOnlyList<string> Lists { get; } = new[] { "keyword", "fuzzy", "vector" };

    /// <summary>The most weight one list may carry: far past any ratio between lists that changes a ranking.</summary>
    public const double MaxWeight = 1000;

    /// <summary>The weights as DOCLENS_SEARCH_WEIGHTS writes them: <c>keyword:1,fuzzy:1,vector:1</c>.</summary>
    public string Text => string.Create(CultureInfo.InvariantCulture, $"keyword:{Keyword},fuzzy:{Fuzzy},vector:{Vector}");

    /// <summary>
    /// DOCLENS_SEARCH_WEIGHTS: comma-separated <c>list:weight</c> entries, a list named once at most, matched without
    /// case, each weight a number from 0 to <see cref="MaxWeight"/>; a list the value does not name keeps its default
    /// weight. Unset is <see cref="Default"/>; a value that cannot be used, or one that leaves every list at 0, is the
    /// default too, and said to be.
    /// </summary>
    internal static SearchWeights Parse(string? configured, List<string> warnings)
    {
        if (configured == null)
            return Default;
        var weights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in configured.Split(','))
        {
            var parts = entry.Split(':');
            var list = parts[0].Trim();
            if (parts.Length != 2 || !Lists.Contains(list, StringComparer.OrdinalIgnoreCase))
                return Refused($"has an entry '{entry.Trim()}' that is not one of {string.Join(", ", Lists.Select(l => l + ":<weight>"))}");
            if (!double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var weight)
                || !double.IsFinite(weight) || weight < 0 || weight > MaxWeight)
                return Refused($"gives {list} the weight '{parts[1].Trim()}', which is not a number from 0 to {MaxWeight}");
            if (!weights.TryAdd(list, weight))
                return Refused($"names {list} twice");
        }
        var parsed = new SearchWeights(weights.GetValueOrDefault("keyword", Default.Keyword),
            weights.GetValueOrDefault("fuzzy", Default.Fuzzy), weights.GetValueOrDefault("vector", Default.Vector));
        if (parsed is { Keyword: 0, Fuzzy: 0, Vector: 0 })
            return Refused("leaves every list at 0, so a search would find nothing");
        return parsed;

        SearchWeights Refused(string problem)
        {
            warnings.Add($"DOCLENS_SEARCH_WEIGHTS='{configured}' {problem}; using {Default.Text}");
            return Default;
        }
    }
}
