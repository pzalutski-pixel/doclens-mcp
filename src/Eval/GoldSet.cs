using System.Text.Json;
using System.Text.Json.Nodes;

namespace DocLensMcp.Eval;

/// <summary>The kinds of search an eval asks, in the order a report lists them, and the row over all of them.</summary>
internal static class QueryKinds
{
    public const string Question = "question";
    public const string Reworded = "reworded";
    public const string Misspelled = "misspelled";
    public const string Overall = "overall";

    /// <summary>The kinds a gold variant may be.</summary>
    public static readonly IReadOnlyList<string> Variants = new[] { Reworded, Misspelled };

    /// <summary>Every row of a report, in order.</summary>
    public static readonly IReadOnlyList<string> Rows = new[] { Question, Reworded, Misspelled, Overall };
}

/// <summary>A passage that answers a question: a document, as its forward-slash path in the corpus, and text quoted from it.</summary>
internal sealed record GoldAnswer(string Document, string Quote);

/// <summary>Another way of asking a question: reworded, or misspelled.</summary>
internal sealed record GoldVariant(string Kind, string Text);

/// <summary>One gold question, the variants that ask it again, and the passages that answer all of them.</summary>
internal sealed record GoldQuestion(string Id, string Text, IReadOnlyList<GoldVariant> Variants, IReadOnlyList<GoldAnswer> Answers);

/// <summary>
/// A fixture's gold, read from its <c>gold.json</c>:
/// <c>{ "questions": [ { "id", "question", "variants": [ { "kind", "text" } ], "answers": [ { "document", "quote" } ] } ] }</c>.
/// Every field is checked as it is read, so gold that does not say what it means stops the eval rather than scoring it.
/// </summary>
internal sealed record GoldSet(IReadOnlyList<GoldQuestion> Questions)
{
    public static GoldSet Load(string path)
    {
        if (!File.Exists(path))
            throw new EvalStoppedException($"no gold file at {path}");
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            throw new EvalStoppedException($"{path} is not JSON: {ex.Message}", ex);
        }
        return Parse(root, path);
    }

    /// <summary>The gold <paramref name="root"/> holds; <paramref name="where"/> names it in every complaint.</summary>
    public static GoldSet Parse(JsonNode? root, string where)
    {
        if (root?["questions"] is not JsonArray questions || questions.Count == 0)
            throw new EvalStoppedException($"{where} holds no \"questions\" array with a question in it");
        var read = new List<GoldQuestion>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < questions.Count; i++)
        {
            var at = $"{where}: question {i + 1}";
            var node = questions[i] as JsonObject ?? throw new EvalStoppedException($"{at} is not an object");
            var id = Text(node, "id", at);
            if (!ids.Add(id))
                throw new EvalStoppedException($"{where}: question id '{id}' is used twice");
            at = $"{where}: question '{id}'";
            read.Add(new GoldQuestion(id, Text(node, "question", at), Variants(node, at), Answers(node, at)));
        }
        return new GoldSet(read);
    }

    private static List<GoldVariant> Variants(JsonObject question, string at)
    {
        if (question["variants"] == null)
            return new List<GoldVariant>();
        if (question["variants"] is not JsonArray variants)
            throw new EvalStoppedException($"{at}: \"variants\" is not an array");
        return variants.Select((node, i) =>
        {
            var where = $"{at}, variant {i + 1}";
            var variant = node as JsonObject ?? throw new EvalStoppedException($"{where} is not an object");
            var kind = Text(variant, "kind", where);
            if (!QueryKinds.Variants.Contains(kind, StringComparer.Ordinal))
                throw new EvalStoppedException($"{where}: kind '{kind}' is not one of {string.Join(", ", QueryKinds.Variants)}");
            return new GoldVariant(kind, Text(variant, "text", where));
        }).ToList();
    }

    private static List<GoldAnswer> Answers(JsonObject question, string at)
    {
        if (question["answers"] is not JsonArray answers || answers.Count == 0)
            throw new EvalStoppedException($"{at} has no \"answers\" array with an answer in it");
        return answers.Select((node, i) =>
        {
            var where = $"{at}, answer {i + 1}";
            var answer = node as JsonObject ?? throw new EvalStoppedException($"{where} is not an object");
            return new GoldAnswer(Text(answer, "document", where), Text(answer, "quote", where));
        }).ToList();
    }

    /// <summary>A string field that holds more than whitespace.</summary>
    private static string Text(JsonObject node, string name, string at)
    {
        var value = node[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (string.IsNullOrWhiteSpace(value))
            throw new EvalStoppedException($"{at} has no \"{name}\" text");
        return value;
    }
}
