using System.Text.RegularExpressions;
using FluentAssertions;

namespace DocLensMcp.Tests;

// A run of one character class is found by a scan, not a NonBacktracking regex of one repeated
// class: the FTS query builder and the index file name use it. The
// scan reads code points, not UTF-16 units, so a letter outside the Basic Multilingual Plane is a word.
public sealed class WordRunsTests
{
    /// <summary>Two letters of CJK Extension B, U+2000B and U+2000C: letters (Lo), each a surrogate pair.</summary>
    private const string Supplementary = "\U0002000B\U0002000C";

    [Fact]
    public void AQuerysWords_AreItsRunsOfLettersAndDigitsAndNothingElse()
    {
        WordRuns.Of("NOT AND \"x\"", underscore: true).Should().Equal("NOT", "AND", "x");
        WordRuns.Of("Re-ordered job!", underscore: true).Should().Equal("Re", "ordered", "job");
        WordRuns.Of("snake_case and café №7 ½ Ⅻ", underscore: true).Should().Equal("snake_case", "and", "café", "7", "½", "Ⅻ");
        WordRuns.Of("snake_case", underscore: false).Should().Equal("snake", "case");
        WordRuns.Of("   ").Should().BeEmpty();
        WordRuns.Of("").Should().BeEmpty();
    }

    [Fact]
    public void Dashed_JoinsEveryRunOfTheRestIntoOneDash()
    {
        WordRuns.Dashed("docs.example.com/docs/handbook").Should().Be("docs-example-com-docs-handbook");
        WordRuns.Dashed("--a  b--").Should().Be("-a-b-");
    }

    /// <summary>
    /// A letter or number is one code point on any plane, so a section holding two letters of CJK
    /// Extension B is found by a search for them; half a surrogate pair alone is no word.
    /// </summary>
    [Fact]
    public void ALetterOutsideTheBasicPlane_IsAWord()
    {
        WordRuns.Of($"section {Supplementary} here", underscore: true).Should().Equal("section", Supplementary, "here");
        WordRuns.Of($"a{Supplementary}b").Should().Equal($"a{Supplementary}b");
        WordRuns.Of("x\uD840y\uDC0Bz").Should().Equal(new[] { "x", "y", "z" }, "a surrogate alone is no letter");
        WordRuns.Of("😀 smile").Should().Equal(new[] { "smile" }, "a symbol outside the plane is no word either");
        WordRuns.Dashed($"a{Supplementary}b").Should().Be("a-b");
    }

    /// <summary>A search for letters outside the Basic Multilingual Plane finds the section that holds them, through the full-text index.</summary>
    [Fact]
    public async Task ASearchForLettersOutsideTheBasicPlane_FindsTheSectionThatHoldsThem()
    {
        using var corpus = TestCorpus.Copy();
        corpus.WriteSource("docs/plane.md", "# Plane\n\n## Names\n\nThe office is called " + Supplementary + " by its staff.\n");
        using var tools = await corpus.LoadedAsync();

        var data = TestCorpus.Data(await tools.SearchAsync(Supplementary, null, null, CancellationToken.None));

        data["passages"]!.Select(u => u["key"]!.ToString()).Should().Equal("docs/plane.md#Plane / Names@1");
    }

    /// <summary>
    /// On text whose letters all lie in the Basic Multilingual Plane, the scan matches the two
    /// equivalent regexes exactly, across other scripts, non-digit numbers, a symbol's surrogate pair,
    /// a lone surrogate and trailing quotes. Beyond that plane the regexes read UTF-16 units and are
    /// no reference: a letter there is a word to the scan and two non-letters to them.
    /// </summary>
    [Fact]
    public void TheScan_FindsTheRunsTheEquivalentRegexesFind_OnTheBasicPlane()
    {
        var random = new Random(74);
        char[] alphabet = { 'a', 'Z', '_', '"', ' ', '-', '!', '7', 'é', 'Ж', '中', '½', 'Ⅻ', '́', '\uD83D', '\uDE00', '\t', '.', '/' };
        for (var n = 0; n < 2000; n++)
        {
            var text = new string(Enumerable.Range(0, random.Next(0, 24)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            WordRuns.Of(text, underscore: true).Should().Equal(Regex.Matches(text, @"[\p{L}\p{N}_]+").Select(m => m.Value), text);
            WordRuns.Dashed(text.ToLowerInvariant()).Should().Be(Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9]+", "-"), text);
        }
    }
}
