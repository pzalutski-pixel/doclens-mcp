namespace DocLensMcp.Domain;

/// <summary>A word of a vocabulary near the word searched for: how many edits apart the two are, and how many pieces hold it.</summary>
internal sealed record Neighbour(string Word, int Edits, int Documents);

/// <summary>
/// What one search of a vocabulary found, in the vocabulary's order, and what it cost: how many prefixes of the
/// vocabulary's words it compared with the word searched for.
/// </summary>
internal sealed record Neighbours(IReadOnlyList<Neighbour> Found, int PrefixesCompared);

/// <summary>
/// The words of a full-text index that are made of the letters <c>a</c> to <c>z</c>, in ordinal order, each with the
/// number of pieces that hold it, searched for the words within a few edits of another. An edit inserts, deletes or
/// substitutes a letter or swaps two neighbouring ones: the optimal string alignment distance, the restricted form of
/// Damerau–Levenshtein. The search walks the sorted words as a trie. Each prefix's row of distances is computed once and
/// shared by every word that starts with it, and a prefix whose row is past the distance everywhere is passed over with all
/// its words by one binary search, since no extension of it can come back within reach. The work is the prefixes within
/// reach of the word and their next letters, which the vocabulary's size bounds only loosely: no word is compared whole
/// unless its every prefix stayed within reach.
/// </summary>
internal sealed class Vocabulary
{
    private readonly string[] _words;
    private readonly int[] _documents;

    /// <summary>A vocabulary of the words given that are made of the letters <c>a</c> to <c>z</c>, each with how many pieces hold it.</summary>
    public Vocabulary(IEnumerable<(string Word, int Documents)> words)
    {
        var kept = words.Where(w => IsLetters(w.Word)).OrderBy(w => w.Word, StringComparer.Ordinal).ToArray();
        _words = kept.Select(w => w.Word).ToArray();
        _documents = kept.Select(w => w.Documents).ToArray();
    }

    /// <summary>How many words the vocabulary holds.</summary>
    public int Count => _words.Length;

    /// <summary>Whether a word is made of the letters <c>a</c> to <c>z</c> and nothing else.</summary>
    public static bool IsLetters(string word) => word.Length > 0 && word.All(c => c is >= 'a' and <= 'z');

    /// <summary>Every word within <paramref name="maxEdits"/> edits of <paramref name="word"/>, the word itself included when held.</summary>
    public Neighbours Near(string word, int maxEdits)
    {
        var n = word.Length;
        // rows[k][j]: the edits between the current prefix's first k letters and the word's first j. A prefix longer than
        // the word by more than the edits allowed is out of reach in every column, so no walk goes deeper than one past that.
        var rows = new int[n + maxEdits + 2][];
        rows[0] = Enumerable.Range(0, n + 1).ToArray();
        var found = new List<Neighbour>();
        var compared = 0;
        var previous = "";
        var depth = 0;
        var i = 0;
        while (i < _words.Length)
        {
            var current = _words[i];
            // The rows computed for the previous word hold for this one as far as the two share a prefix.
            depth = Math.Min(depth, previous.AsSpan().CommonPrefixLength(current));
            previous = current;
            var outOfReach = false;
            while (depth < current.Length)
            {
                var row = rows[depth + 1] ??= new int[n + 1];
                var nearest = NextRow(rows, depth, current, word, row);
                compared++;
                depth++;
                if (nearest > maxEdits)
                {
                    outOfReach = true;
                    break;
                }
            }
            if (outOfReach)
            {
                i = FirstWithout(current, depth, i + 1);
                depth--;
                continue;
            }
            if (rows[depth][n] <= maxEdits)
                found.Add(new Neighbour(current, rows[depth][n], _documents[i]));
            i++;
        }
        return new Neighbours(found, compared);
    }

    /// <summary>
    /// Fills <paramref name="row"/> with the distances from the first <paramref name="k"/> + 1 letters of
    /// <paramref name="term"/> to each prefix of <paramref name="word"/>, from the rows of its shorter prefixes, and returns
    /// the least of them.
    /// </summary>
    private static int NextRow(int[][] rows, int k, string term, string word, int[] row)
    {
        var above = rows[k];
        var letter = term[k];
        row[0] = k + 1;
        var least = row[0];
        for (var j = 1; j <= word.Length; j++)
        {
            var edits = Math.Min(Math.Min(above[j] + 1, row[j - 1] + 1), above[j - 1] + (letter == word[j - 1] ? 0 : 1));
            if (k > 0 && j > 1 && letter == word[j - 2] && term[k - 1] == word[j - 1])
                edits = Math.Min(edits, rows[k - 1][j - 2] + 1);
            row[j] = edits;
            least = Math.Min(least, edits);
        }
        return least;
    }

    /// <summary>
    /// The first index from <paramref name="from"/> on whose word does not start with the first <paramref name="length"/>
    /// letters of <paramref name="word"/>. The words that do follow <paramref name="word"/> in one run, so a binary search finds its end.
    /// </summary>
    private int FirstWithout(string word, int length, int from)
    {
        var prefix = word.AsSpan(0, length);
        var (low, high) = (from, _words.Length);
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (_words[middle].AsSpan().StartsWith(prefix))
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }
}
