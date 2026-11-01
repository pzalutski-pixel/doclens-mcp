using System.Text;
using DocLensMcp.Application.Queries;

namespace DocLensMcp.Eval;

/// <summary>
/// Where a quote lies among one document's pieces. The pieces' texts are read in order as one text, each
/// run of whitespace in them, and the break between two pieces, read as one space, and the quote is read
/// the same way; the pieces the quote's text falls in are the ones it lies in. A quote that crosses from
/// one piece into the next lies in both, so gold survives any change to how text is cut.
/// </summary>
internal static class QuoteLocator
{
    /// <summary>
    /// The indexes of the pieces the quote lies in, in order, and how many times the document holds it;
    /// the indexes are those of its one place, and empty unless it is held exactly once.
    /// </summary>
    public static (IReadOnlyList<int> Units, int Occurrences) Find(string quote, IReadOnlyList<string> unitTexts)
    {
        var needle = new StringBuilder();
        Collapse(quote.Normalize(NormalizationForm.FormC), needle, owners: null, owner: 0);
        var text = new StringBuilder();
        var owners = new List<int>();
        for (var i = 0; i < unitTexts.Count; i++)
            Collapse(unitTexts[i], text, owners, i);
        if (needle.Length == 0)
            return (Array.Empty<int>(), 0);

        var haystack = text.ToString();
        var sought = needle.ToString();
        var first = haystack.IndexOf(sought, StringComparison.Ordinal);
        var occurrences = 0;
        for (var at = first; at >= 0; at = haystack.IndexOf(sought, at + 1, StringComparison.Ordinal))
            occurrences++;
        if (occurrences != 1)
            return (Array.Empty<int>(), occurrences);
        var units = owners.Skip(first).Take(sought.Length).Where(o => o >= 0).Distinct().ToList();
        return (units, 1);
    }

    /// <summary>
    /// Appends <paramref name="source"/> to <paramref name="into"/> with every run of whitespace read as one
    /// space and none at either end of the whole, recording beside each character the piece it came from;
    /// a space belongs to no piece (-1), so it never makes a piece one a quote lies in.
    /// </summary>
    private static void Collapse(string source, StringBuilder into, List<int>? owners, int owner)
    {
        var pendingSpace = into.Length > 0;
        foreach (var c in source)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = into.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                into.Append(' ');
                owners?.Add(-1);
                pendingSpace = false;
            }
            into.Append(c);
            owners?.Add(owner);
        }
    }
}

/// <summary>
/// The relevant ids of each gold question: the keys of the pieces its answers' quotes lie in, found in the
/// pieces the index holds, so they are what a search answer names.
/// </summary>
internal static class GoldUnits
{
    /// <summary>
    /// Each question's relevant keys, by question id. <paramref name="unitsOf"/> gives a document's pieces, or
    /// null when the corpus holds no such document. An answer whose document is not in the corpus, or
    /// whose quote is not in its document exactly once, stops the eval, naming the question.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Of(GoldSet gold, Func<string, IReadOnlyList<StoredUnit>?> unitsOf)
    {
        var documents = new Dictionary<string, IReadOnlyList<StoredUnit>?>(StringComparer.Ordinal);
        var relevant = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var question in gold.Questions)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var answer in question.Answers)
            {
                if (!documents.TryGetValue(answer.Document, out var units))
                    documents[answer.Document] = units = unitsOf(answer.Document);
                if (units == null)
                    throw new EvalStoppedException($"question '{question.Id}': the corpus holds no document '{answer.Document}'");
                var (found, occurrences) = QuoteLocator.Find(answer.Quote, units.Select(u => u.Text).ToList());
                if (occurrences == 0)
                    throw new EvalStoppedException(
                        $"question '{question.Id}': {answer.Document} does not hold the quote \"{Clip(answer.Quote)}\"");
                if (occurrences > 1)
                    throw new EvalStoppedException($"question '{question.Id}': {answer.Document} holds the quote \"{Clip(answer.Quote)}\" "
                        + $"{occurrences} times; quote enough of it to name one place");
                keys.UnionWith(found.Select(i => units[i].Key));
            }
            relevant[question.Id] = keys;
        }
        return relevant;
    }

    private static string Clip(string quote) => QuotedText.Of(quote, 80);
}
