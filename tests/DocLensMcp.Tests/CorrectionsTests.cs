using FluentAssertions;

namespace DocLensMcp.Tests;

// Which corrections replace a word the index does not hold in the fuzzy query, and which queries a search runs.
// A vocabulary of stems is written out where the rule is the point, and read from a loaded index where the point is
// that the stems compared are the ones the index holds.
public sealed class CorrectionsTests
{
    private static Vocabulary Stems(params (string Stem, int Documents)[] stems) => new(stems);

    [Fact]
    public void AWordOfThreeToFiveLetters_IsCorrectedWithinOneEdit_ALongerOneWithinTwo()
    {
        var vocabulary = Stems(("chunk", 4), ("chant", 9), ("asteroid", 2), ("steroid", 5), ("asterisk", 1));

        // "chnks" stems as "chnk": one edit from "chunk", two from "chant".
        Corrections.For("chnks", vocabulary).Should().Equal("chunk");
        // "adteroid" has eight letters: "asteroid" is one edit away, "steroid" two, "asterisk" more.
        Corrections.For("adteroid", vocabulary).Should().Equal("asteroid", "steroid");
    }

    /// <summary>
    /// What is compared is the stem, so its length says how far a correction may be, not the word's: "going" stems as "go",
    /// which is one edit from "g", "o" and "gt" and too short to be a misspelling of any; "running" stems as "run".
    /// </summary>
    [Fact]
    public void AWordWhoseStemIsShorter_IsCorrectedAsFarAsItsStemAllows()
    {
        var vocabulary = Stems(("g", 9), ("o", 9), ("gt", 9), ("goe", 9), ("rune", 1), ("ran", 2), ("rn", 1), ("bin", 9));

        Corrections.For("going", vocabulary).Should().BeEmpty();
        Corrections.For("running", vocabulary).Should().Equal(new[] { "ran", "rn", "rune" }, "each is one edit from \"run\", and \"bin\" is two");
    }

    [Fact]
    public void AtMostThree_TheClosestFirst_ThenTheMostWidelyHeld_ThenInOrder()
    {
        var vocabulary = Stems(("cart", 1), ("care", 5), ("card", 5), ("carp", 9), ("bart", 2), ("carts", 1), ("ca", 7));

        // Four stems are one edit from "carx"; "bart", "carts" and "ca" are two, out of reach of a four-letter word.
        // The cap keeps three: the most widely held first, then "card" before "care", and "cart" is left out.
        Corrections.For("carx", vocabulary).Should().Equal("carp", "card", "care");
        Corrections.For("cxrt", vocabulary).Should().Equal("cart");
    }

    [Fact]
    public void NoCorrection_IsAFunctionWord_AndOnlyWordsOfThreeOrMoreLettersAreCorrected()
    {
        var vocabulary = Stems(("the", 50), ("ten", 1), ("tea", 1), ("x", 1), ("xyz", 1));

        Corrections.For("teh", vocabulary).Should().Equal("tea", "ten");
        Corrections.For("xy", vocabulary).Should().BeEmpty("a word of two letters is too short to correct");
        Corrections.For("xy2", vocabulary).Should().BeEmpty("a word with a digit is not one the stemmer reads");
    }

    [Fact]
    public void ACorrection_IsWrittenAsAWordTheIndexStemsToIt()
    {
        // "univers" stemmed again would be "univ": the query asks for "universe", which the index holds as "univers".
        Corrections.For("unverse", Stems(("univers", 3))).Should().Equal("universe");
    }

    [Fact]
    public async Task TheIndexsOwnStems_AreWhatMisspellingsAreComparedWith()
    {
        using var corpus = TestCorpus.Copy();
        corpus.WriteSource("docs/space.md", "# Space\n\nAn asteroid should be cut into chunks before it is sold in 2025 by job_id.\n");
        using var tools = await corpus.LoadedAsync();
        var units = tools.Corpus.Units;
        var vocabulary = units.Vocabulary();

        Corrections.For("adteroid", vocabulary).Should().Equal("asteroid");
        Corrections.For("shoujld", vocabulary).Should().Equal("should");
        Corrections.For("chnks", vocabulary).Should().Equal(new[] { "chunk" }, "the index holds \"chunks\" as \"chunk\"");
        vocabulary.Near("2025", 0).Found.Concat(vocabulary.Near("job_id", 0).Found).Should().BeEmpty("only stems of the letters a to z are corrections");
        units.Vocabulary().Should().BeSameAs(vocabulary, "the vocabulary is read again only after the index changes");
    }

    [Fact]
    public async Task AWordADocumentAdds_IsInTheVocabularyReadAfterIt()
    {
        using var corpus = TestCorpus.Copy();
        using var tools = await corpus.LoadedAsync();
        var before = tools.Corpus.Units.Vocabulary();
        Corrections.For("zepelin", before).Should().BeEmpty();

        corpus.WriteSource("docs/air.md", "# Air\n\nThe zeppelin lands at noon.\n");
        await tools.SearchAsync("noon", null, null, CancellationToken.None);

        var after = tools.Corpus.Units.Vocabulary();
        after.Should().NotBeSameAs(before, "the index took writes since the vocabulary was read");
        Corrections.For("zepelin", after).Should().Equal("zeppelin");
    }

    [Fact]
    public async Task WordsTheIndexHolds_AreLeftAlone_AndAMissingOneIsReplacedByItsCorrections()
    {
        using var corpus = TestCorpus.Copy();
        using var tools = await corpus.LoadedAsync();
        var units = tools.Corpus.Units;

        var held = SearchQueries.For(new[] { "heartbeats", "worker" }, units, fuzzy: true);
        held.Keyword.Should().Be("\"heartbeats\" OR \"worker\"", "a word the index holds matches its stem, not as a prefix");
        held.Fuzzy.Should().BeNull("no word needed correcting");

        var misspelled = SearchQueries.For(new[] { "heartbeets", "worker" }, units, fuzzy: true);
        misspelled.Keyword.Should().Be("\"heartbeets\"* OR \"worker\"", "a word the index does not hold matches as a prefix");
        misspelled.Fuzzy.Should().Be("\"heartbeat\" OR \"worker\"");

        SearchQueries.For(new[] { "heartbeets", "worker" }, units, fuzzy: false).Fuzzy.Should().BeNull();
    }
}
