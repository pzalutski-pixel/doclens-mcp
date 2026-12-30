using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Storage;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// The ids a caller likely meant by one the corpus does not hold, found by name, the last part of an id without its
/// extension, since a guessed or remembered path goes wrong in its folders first: the ids of the same name, and those
/// whose name is as few edits away as a misspelled word's correction may be (<see cref="Corrections.MaxEdits"/>). Fewest
/// edits come first, then a name with the same extension, then the path fewest edits from the one asked for. Case is
/// ignored. When no name is near there is none, however alike the paths are.
/// </summary>
internal static class ClosestIds
{
    /// <summary>The most ids suggested for one that is not held.</summary>
    public const int Most = 5;

    /// <summary>
    /// The closest of <paramref name="ids"/> to <paramref name="asked"/>, as an error gives them, each written as
    /// <paramref name="keys"/> writes an id; null when none is near.
    /// </summary>
    public static ClosestContext? To(string asked, IEnumerable<string> ids, SourceKeyFormatter keys)
    {
        var path = asked.ToLowerInvariant();
        var named = ids.ToLookup(id => NameOf(id.ToLowerInvariant()), StringComparer.Ordinal);
        var near = Within(Corrections.MaxEdits(NameOf(path)), NameOf(path), named.Select(name => name.Key))
            .SelectMany(name => named[name.Key].Select(id => (Id: id, Path: id.ToLowerInvariant(), Edits: name.Value)))
            .ToList();
        if (near.Count == 0)
            return null;
        // No path is more edits away than the longer of the two is long.
        var paths = Within(near.Select(n => n.Path.Length).Append(path.Length).Max(), path,
            near.Select(n => n.Path).Distinct(StringComparer.Ordinal));
        return new ClosestContext(near.OrderBy(n => n.Edits)
            .ThenBy(n => Path.GetExtension(n.Path) != Path.GetExtension(path))
            .ThenBy(n => paths[n.Path])
            .ThenBy(n => n.Id, StringComparer.Ordinal)
            .Take(Most).Select(n => keys.SourceId(n.Id)).ToList());
    }

    private static string NameOf(string id) => FailedSourceRecorder.DefaultTitle(id);

    /// <summary>Those of <paramref name="words"/> within <paramref name="edits"/> of <paramref name="word"/>, each with how many it is away.</summary>
    private static Dictionary<string, int> Within(int edits, string word, IEnumerable<string> words) =>
        new Vocabulary(words.Select(w => (w, 1))).Near(word, edits).Found
            .ToDictionary(n => n.Word, n => n.Edits, StringComparer.Ordinal);
}
