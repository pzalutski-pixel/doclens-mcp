using System.Globalization;

namespace DocLensMcp.Configuration;

/// <summary>
/// The weight keyword search's BM25 gives a match in each column of a piece's full-text row: <see cref="Text"/>, the
/// piece's own text; <see cref="Title"/>, its document's title; and <see cref="Heading"/>, its heading path. A match in a
/// column of weight 0 adds nothing to a piece's score. DOCLENS_KEYWORD_WEIGHTS sets them, as <see cref="Written"/>
/// writes them.
/// </summary>
internal sealed record KeywordWeights(double Text, double Title, double Heading)
{
    /// <summary>
    /// A title counts as much as the text and a heading path half as much. Every piece of a section, and of each section
    /// under it, carries the same heading path, so a word there tells a section apart but none of its pieces, and a
    /// heading that merely shares the question's words would otherwise outrank the piece that answers it.
    /// </summary>
    public static KeywordWeights Default { get; } = new(1.0, 1.0, 0.5);

    /// <summary>The names of the columns, in the order <see cref="Written"/> writes them.</summary>
    public static IReadOnlyList<string> Columns { get; } = new[] { "text", "title", "heading" };

    /// <summary>The most weight one column may carry: far past any ratio between columns that changes a ranking.</summary>
    public const double MaxWeight = 1000;

    /// <summary>The three weights, in the order of the columns they weigh.</summary>
    public (double Text, double Title, double Heading) Weights => (Text, Title, Heading);

    /// <summary>The weights as DOCLENS_KEYWORD_WEIGHTS writes them: <c>text:1,title:1,heading:0.5</c>.</summary>
    public string Written => string.Create(CultureInfo.InvariantCulture, $"text:{Text},title:{Title},heading:{Heading}");

    /// <summary>
    /// DOCLENS_KEYWORD_WEIGHTS: comma-separated <c>column:weight</c> entries, a column named once at most, matched without
    /// case, each weight a number from 0 to <see cref="MaxWeight"/>; a column the value does not name keeps its default
    /// weight. Unset is <see cref="Default"/>; a value that cannot be used, or one that leaves every column at 0, is the
    /// default too, and said to be.
    /// </summary>
    internal static KeywordWeights Parse(string? configured, List<string> warnings)
    {
        if (configured == null)
            return Default;
        var weights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in configured.Split(','))
        {
            var parts = entry.Split(':');
            var column = parts[0].Trim();
            if (parts.Length != 2 || !Columns.Contains(column, StringComparer.OrdinalIgnoreCase))
                return Refused($"has an entry '{entry.Trim()}' that is not one of {string.Join(", ", Columns.Select(c => c + ":<weight>"))}");
            if (!double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var weight)
                || !double.IsFinite(weight) || weight < 0 || weight > MaxWeight)
                return Refused($"gives {column} the weight '{parts[1].Trim()}', which is not a number from 0 to {MaxWeight}");
            if (!weights.TryAdd(column, weight))
                return Refused($"names {column} twice");
        }
        var parsed = new KeywordWeights(weights.GetValueOrDefault("text", Default.Text),
            weights.GetValueOrDefault("title", Default.Title), weights.GetValueOrDefault("heading", Default.Heading));
        if (parsed is { Text: 0, Title: 0, Heading: 0 })
            return Refused("leaves every column at 0, so a keyword search would find nothing");
        return parsed;

        KeywordWeights Refused(string problem)
        {
            warnings.Add($"DOCLENS_KEYWORD_WEIGHTS='{configured}' {problem}; using {Default.Written}");
            return Default;
        }
    }
}
