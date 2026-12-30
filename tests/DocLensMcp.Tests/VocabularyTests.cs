using FluentAssertions;

namespace DocLensMcp.Tests;

// The vocabulary's search for the words within a few edits of another. What it finds is checked against a
// comparison of every word with the edit distance written out plainly; what it costs is checked by the prefixes it
// compares, against the prefixes a comparison of every word would.
public sealed class VocabularyTests
{
    private static Vocabulary Of(params string[] words) => new(words.Select(w => (w, 1)));

    [Fact]
    public void AnEdit_InsertsDeletesSubstitutesOrSwapsALetter()
    {
        var vocabulary = Of("abcd", "abdc", "abcde", "abd", "abce", "badc", "xbcdx", "abcdef");

        vocabulary.Near("abcd", 1).Found.Select(n => (n.Word, n.Edits)).Should().Equal(
            ("abcd", 0), ("abcde", 1), ("abce", 1), ("abd", 1), ("abdc", 1));
        vocabulary.Near("abcd", 2).Found.Select(n => (n.Word, n.Edits)).Should().Equal(
            ("abcd", 0), ("abcde", 1), ("abcdef", 2), ("abce", 1), ("abd", 1), ("abdc", 1), ("badc", 2), ("xbcdx", 2));
    }

    [Fact]
    public void AWordOfAnyCharacters_IsHeld_WithHowManyHoldIt()
    {
        var vocabulary = new Vocabulary(new[] { ("rfc-2025", 1), ("job", 3), ("café", 1), ("rfc_2052", 1), ("jobs", 2) });

        vocabulary.Count.Should().Be(5);
        vocabulary.Near("job", 1).Found.Should().Equal(new Neighbour("job", 0, 3), new Neighbour("jobs", 1, 2));
        vocabulary.Near("rfc-2052", 1).Found.Select(n => n.Word).Should().Equal("rfc-2025", "rfc_2052");
    }

    [Fact]
    public void WhatTheSearchFinds_IsWhatComparingEveryWordFinds()
    {
        // Short words from an alphabet of five letters, so most have many neighbours and the walk passes over many prefixes.
        var random = new Random(7);
        var words = Enumerable.Range(0, 4000).Select(_ => Word(random, "abcde", 1, 7)).Distinct().ToArray();
        var vocabulary = Of(words);
        var sorted = words.OrderBy(w => w, StringComparer.Ordinal).ToList();

        for (var q = 0; q < 200; q++)
        {
            var word = Word(random, "abcdef", 2, 8);
            var edits = 1 + (q % 2);
            var expected = sorted.Select(w => (Word: w, Edits: OptimalStringAlignment(word, w))).Where(p => p.Edits <= edits).ToList();
            vocabulary.Near(word, edits).Found.Select(n => (n.Word, n.Edits)).Should().Equal(expected, $"the words within {edits} of {word}");
        }
    }

    [Fact]
    public void OnALargeVocabulary_TheSearchComparesAFractionOfItsPrefixes()
    {
        // 200,000 random words of 2 to 14 letters: denser in short prefixes than any language, so every prefix of one or
        // two letters is in reach of a word two edits away. Comparing every word would compare each distinct prefix once.
        var random = new Random(11);
        var words = Enumerable.Range(0, 200_000).Select(_ => Word(random, "abcdefghijklmnopqrstuvwxyz", 2, 14)).Distinct().ToArray();
        var vocabulary = Of(words.Concat(new[] { "asteroid", "should", "chunk" }).ToArray());
        var prefixes = DistinctPrefixes(words);
        prefixes.Should().BeGreaterThan(900_000);

        var twoEdits = vocabulary.Near("adteroid", 2);
        twoEdits.Found.Should().Contain(new Neighbour("asteroid", 1, 1));
        twoEdits.PrefixesCompared.Should().BeLessThan(prefixes / 10, "two edits compare under a tenth of the prefixes");

        var oneEdit = vocabulary.Near("chnk", 1);
        oneEdit.Found.Should().Contain(new Neighbour("chunk", 1, 1));
        oneEdit.PrefixesCompared.Should().BeLessThan(prefixes / 100, "one edit compares under a hundredth of them");
    }

    private static string Word(Random random, string letters, int min, int max) =>
        new(Enumerable.Range(0, random.Next(min, max + 1)).Select(_ => letters[random.Next(letters.Length)]).ToArray());

    private static int DistinctPrefixes(IEnumerable<string> words)
    {
        var count = 0;
        var previous = "";
        foreach (var word in words.OrderBy(w => w, StringComparer.Ordinal))
        {
            count += word.Length - previous.AsSpan().CommonPrefixLength(word);
            previous = word;
        }
        return count;
    }

    /// <summary>The edits between two words, a swap of neighbouring letters counting as one, by the full table.</summary>
    private static int OptimalStringAlignment(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
            d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++)
            d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }
}
