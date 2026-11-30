using System.Buffers;
using System.Globalization;
using System.Text;

namespace DocLensMcp.Domain;

/// <summary>
/// Finds runs of word characters (letters and numbers as <c>\p{L}</c> and <c>\p{N}</c> name them, and
/// <c>_</c> when asked) in one pass over the code points; a surrogate pair is one code point, a lone
/// surrogate is no letter. It is a scan rather than a regex because a NonBacktracking regex can match
/// one character past a word, such as <c>x"</c> at the end of <c>NOT AND "x"</c>.
/// </summary>
internal static class WordRuns
{
    /// <summary>Whether a code point is a letter or a number; with <paramref name="underscore"/>, <c>_</c> too.</summary>
    public static bool IsWord(Rune rune, bool underscore = false) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
            or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
            or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber
        || (underscore && rune.Value == '_');

    /// <summary>Every maximal run of word code points, in the order the text holds them.</summary>
    public static List<string> Of(string text, bool underscore = false)
    {
        var runs = new List<string>();
        var start = -1;
        var i = 0;
        while (i <= text.Length)
        {
            var (word, width) = i < text.Length ? At(text, i, c => IsWord(c, underscore)) : (false, 1);
            if (word && start < 0)
                start = i;
            else if (!word && start >= 0)
            {
                runs.Add(text[start..i]);
                start = -1;
            }
            i += width;
        }
        return runs;
    }

    /// <summary>The text with every run of code points outside <c>a–z</c> and <c>0–9</c> made one dash.</summary>
    public static string Dashed(string text) => Joined(text, '-', c => c.Value is >= 'a' and <= 'z' or >= '0' and <= '9');

    private static string Joined(string text, char separator, Func<Rune, bool> kept)
    {
        var joined = new StringBuilder(text.Length);
        var gap = false;
        for (var i = 0; i < text.Length;)
        {
            var (keep, width) = At(text, i, kept);
            if (keep)
            {
                joined.Append(text, i, width);
                gap = false;
            }
            else if (!gap)
            {
                joined.Append(separator);
                gap = true;
            }
            i += width;
        }
        return joined.ToString();
    }

    /// <summary>Whether the code point at <paramref name="index"/> passes, and how many UTF-16 units it takes; a surrogate alone is one unit that passes nothing.</summary>
    private static (bool Passes, int Width) At(string text, int index, Func<Rune, bool> test) =>
        Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var width) == OperationStatus.Done
            ? (test(rune), width)
            : (false, 1);
}
