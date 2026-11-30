using FluentAssertions;

namespace DocLensMcp.Tests;

// A text past a model's window is cut to its longest start that fits, counted by the model's tokenizer; here
// the tokenizer is a stand-in that counts one token a word plus the two special tokens an encoder adds.
public sealed class TokenWindowTests
{
    private static int Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length + 2;

    [Fact]
    public void AText_ThatFits_IsKeptWhole()
    {
        TokenWindow.Fit("three short words", 5, Words).Should().Be("three short words");
        TokenWindow.Fit("", 5, Words).Should().BeEmpty();
    }

    [Fact]
    public void AText_PastTheLimit_IsItsLongestStartThatFits_EndingAtAWord()
    {
        var text = string.Join(' ', Enumerable.Range(1, 1000).Select(i => $"word{i}"));

        var fitted = TokenWindow.Fit(text, 12, Words);

        fitted.Should().Be(string.Join(' ', Enumerable.Range(1, 10).Select(i => $"word{i}")));
        Words(fitted).Should().Be(12, "as many words as fit, and not one more");
    }

    [Fact]
    public void ACut_NeverSplitsASurrogatePair()
    {
        var text = string.Concat(Enumerable.Repeat("\U0001F600", 100));

        // One token a character, counted as the tokenizer would see each half pair: the cut lands between pairs.
        var fitted = TokenWindow.Fit(text, 41, t => t.Length + 2);

        fitted.Length.Should().BeLessThanOrEqualTo(39);
        char.IsHighSurrogate(fitted[^1]).Should().BeFalse();
        fitted.Should().Be(string.Concat(Enumerable.Repeat("\U0001F600", fitted.Length / 2)));
    }

    /// <summary>A huge input is cut to a bounded start before it is counted, so the tokenizer never reads all of it.</summary>
    [Fact]
    public void AHugeText_IsNeverCountedWhole()
    {
        var text = new string('x', 10_000_000);
        var longest = 0;

        var fitted = TokenWindow.Fit(text, 8, t =>
        {
            longest = Math.Max(longest, t.Length);
            return (t.Length / 4) + 2;
        });

        longest.Should().BeLessThanOrEqualTo(8 * TokenWindow.MaxCharsPerToken);
        fitted.Length.Should().Be(27, "(27 / 4) + 2 is 8, and 28 characters would be 9 tokens");
    }

    /// <summary>Every answer is checked against the limit, so a start that only looked as if it fit is never given.</summary>
    [Fact]
    public void TheAnswer_IsAlwaysWithinTheLimit()
    {
        var text = string.Join(' ', Enumerable.Range(1, 300).Select(i => new string('a', i % 7 + 1)));
        foreach (var limit in new[] { 3, 10, 50, 200 })
            Words(TokenWindow.Fit(text, limit, Words)).Should().BeLessThanOrEqualTo(limit);
    }

    /// <summary>
    /// A reranker reads the question with each passage in one window: the question keeps at most half of it, and each
    /// passage is cut to what the question leaves, so no pair is longer than the window.
    /// </summary>
    [Fact]
    public void ARerankersPair_KeepsTheQuestionToHalfTheWindow_AndCutsEachPassageToTheRest()
    {
        var question = string.Join(' ', Enumerable.Range(1, 12).Select(i => $"q{i}"));
        var passage = string.Join(' ', Enumerable.Range(1, 30).Select(i => $"p{i}"));

        var (asked, room) = TokenWindow.Question(question, 20, Words);

        asked.Should().Be("q1 q2 q3 q4 q5 q6 q7 q8", "8 words and the 2 special tokens are half of 20");
        room.Should().Be(10);
        var cut = TokenWindow.Fit(passage, room, Words);
        cut.Should().Be("p1 p2 p3 p4 p5 p6 p7 p8");
        (Words(asked) + Words(cut)).Should().Be(20, "the pair fills the window and goes no further");
        TokenWindow.Question("q1 q2", 20, Words).Should().Be(("q1 q2", 16), "a short question leaves the passage the rest");
    }
}
