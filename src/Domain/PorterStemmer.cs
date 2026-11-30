namespace DocLensMcp.Domain;

/// <summary>
/// The Porter stemmer exactly as SQLite's FTS5 <c>porter</c> tokenizer applies it, so a word stemmed here is the term
/// the full-text index holds for it. It is defined for words of the letters <c>a</c> to <c>z</c>: a word shorter than
/// three letters or longer than sixty-four is its own stem, as the tokenizer passes it through. The steps and their
/// conditions follow the tokenizer's: <c>m</c> is the number of vowel-consonant runs, <c>y</c> is a vowel after a
/// consonant, <c>*v*</c> asks for a vowel (a <c>y</c> past the first letter counts) and <c>*o</c> for a final
/// consonant-vowel-consonant whose last letter is not <c>w</c>, <c>x</c> or <c>y</c>.
/// </summary>
internal static class PorterStemmer
{
    private const int MinLength = 3;
    private const int MaxLength = 64;

    private enum Condition { MGreaterThan0, MGreaterThan1, MGreaterThan1EndingSOrT }

    private sealed record Rule(string Suffix, string Replacement, Condition When);

    private static readonly Rule[] _step2 = Rules(Condition.MGreaterThan0,
        "ational", "ate", "tional", "tion", "enci", "ence", "anci", "ance", "izer", "ize", "logi", "log", "bli", "ble",
        "alli", "al", "entli", "ent", "eli", "e", "ousli", "ous", "ization", "ize", "ation", "ate", "ator", "ate",
        "alism", "al", "iveness", "ive", "fulness", "ful", "ousness", "ous", "aliti", "al", "iviti", "ive", "biliti", "ble");

    private static readonly Rule[] _step3 = Rules(Condition.MGreaterThan0,
        "ical", "ic", "ness", "", "icate", "ic", "iciti", "ic", "ful", "", "ative", "", "alize", "al");

    private static readonly Rule[] _step4 = Rules(Condition.MGreaterThan1,
            "al", "", "ance", "", "ence", "", "er", "", "ic", "", "able", "", "ible", "", "ant", "", "ement", "", "ment", "", "ent", "")
        .Append(new Rule("ion", "", Condition.MGreaterThan1EndingSOrT))
        .Concat(Rules(Condition.MGreaterThan1, "ou", "", "ism", "", "ate", "", "iti", "", "ous", "", "ive", "", "ize", ""))
        .ToArray();

    /// <summary>The stem of a word of the letters <c>a</c> to <c>z</c>.</summary>
    public static string Stem(string word)
    {
        if (word.Length < MinLength || word.Length > MaxLength)
            return word;
        var b = word.ToCharArray();
        var n = b.Length;

        Step1A(b, ref n);
        if (Step1B(b, ref n) && !Step1B2(b, ref n))
        {
            var last = b[n - 1];
            if (!IsVowel(last, false) && last != 'l' && last != 's' && last != 'z' && last == At(b, n - 2))
                n--;
            else if (MEquals1(b, n) && EndsCvc(b, n))
                b[n++] = 'e';
        }
        if (b[n - 1] == 'y' && HasVowel(b, n - 1))
            b[n - 1] = 'i';
        Apply(b, ref n, _step2);
        Apply(b, ref n, _step3);
        Apply(b, ref n, _step4);
        if (b[n - 1] == 'e' && (MGreaterThan1(b, n - 1) || (MEquals1(b, n - 1) && !EndsCvc(b, n - 1))))
            n--;
        if (n > 1 && b[n - 1] == 'l' && b[n - 2] == 'l' && MGreaterThan1(b, n - 1))
            n--;
        return new string(b, 0, n);
    }

    /// <summary>
    /// A word the tokenizer turns into <paramref name="stem"/>, for asking the index for that stem: the stem itself, or
    /// the stem with an <c>e</c> after it when stemming the stem again would shorten it (<c>univers</c> would become
    /// <c>univ</c>, and <c>universe</c> is <c>univers</c>); null when neither is.
    /// </summary>
    public static string? WordFor(string stem) =>
        Stem(stem) == stem ? stem
        : Stem(stem + "e") == stem ? stem + "e"
        : null;

    /// <summary><c>sses</c> to <c>ss</c>, <c>ies</c> to <c>i</c>, <c>ss</c> kept, any other final <c>s</c> dropped.</summary>
    private static void Step1A(char[] b, ref int n)
    {
        if (b[n - 1] != 's')
            return;
        if (b[n - 2] == 'e')
            n -= (n > 4 && b[n - 4] == 's' && b[n - 3] == 's') || (n > 3 && b[n - 3] == 'i') ? 2 : 1;
        else if (b[n - 2] != 's')
            n--;
    }

    /// <summary><c>eed</c> to <c>ee</c> when m &gt; 0; <c>ed</c> or <c>ing</c> dropped when the rest holds a vowel, which the next step tidies; true when one was dropped.</summary>
    private static bool Step1B(char[] b, ref int n)
    {
        if (Ends(b, n, "eed"))
        {
            if (MGreaterThan0(b, n - 3))
                n--;
            return false;
        }
        foreach (var suffix in new[] { "ed", "ing" })
        {
            if (Ends(b, n, suffix))
            {
                if (!HasVowel(b, n - suffix.Length))
                    return false;
                n -= suffix.Length;
                return true;
            }
        }
        return false;
    }

    /// <summary><c>at</c>, <c>bl</c> and <c>iz</c> get their <c>e</c> back.</summary>
    private static bool Step1B2(char[] b, ref int n)
    {
        foreach (var ending in new[] { "at", "bl", "iz" })
        {
            if (Ends(b, n, ending))
            {
                b[n++] = 'e';
                return true;
            }
        }
        return false;
    }

    /// <summary>The first rule whose suffix the word ends with, and is longer than, replaces it when its condition holds.</summary>
    private static void Apply(char[] b, ref int n, Rule[] rules)
    {
        foreach (var rule in rules)
        {
            if (!Ends(b, n, rule.Suffix))
                continue;
            var stem = n - rule.Suffix.Length;
            var holds = rule.When switch
            {
                Condition.MGreaterThan0 => MGreaterThan0(b, stem),
                Condition.MGreaterThan1EndingSOrT => (b[stem - 1] == 's' || b[stem - 1] == 't') && MGreaterThan1(b, stem),
                _ => MGreaterThan1(b, stem)
            };
            if (holds)
            {
                rule.Replacement.CopyTo(0, b, stem, rule.Replacement.Length);
                n = stem + rule.Replacement.Length;
            }
            return;
        }
    }

    /// <summary>Whether the first <paramref name="n"/> letters end with <paramref name="suffix"/> and hold more than it.</summary>
    private static bool Ends(char[] b, int n, string suffix) =>
        n > suffix.Length && new ReadOnlySpan<char>(b, n - suffix.Length, suffix.Length).SequenceEqual(suffix);

    private static char At(char[] b, int index) => index >= 0 ? b[index] : '\0';

    private static bool IsVowel(char c, bool yIsVowel) => c is 'a' or 'e' or 'i' or 'o' or 'u' || (yIsVowel && c == 'y');

    /// <summary>
    /// Where the first vowel-consonant run of <c>b[start..end)</c> ends, or 0 when it holds none; a <c>y</c> is a vowel
    /// after a consonant, and <paramref name="afterConsonant"/> says whether the letter before <paramref name="start"/> was one.
    /// </summary>
    private static int VowelConsonantEnd(char[] b, int start, int end, bool afterConsonant)
    {
        var consonant = afterConsonant;
        var i = start;
        for (; i < end; i++)
        {
            consonant = !IsVowel(b[i], consonant);
            if (!consonant)
                break;
        }
        for (i++; i < end; i++)
        {
            consonant = !IsVowel(b[i], consonant);
            if (consonant)
                return i + 1;
        }
        return 0;
    }

    private static bool MGreaterThan0(char[] b, int n) => VowelConsonantEnd(b, 0, n, false) != 0;

    private static bool MGreaterThan1(char[] b, int n)
    {
        var first = VowelConsonantEnd(b, 0, n, false);
        return first != 0 && VowelConsonantEnd(b, first, n, true) != 0;
    }

    private static bool MEquals1(char[] b, int n)
    {
        var first = VowelConsonantEnd(b, 0, n, false);
        return first != 0 && VowelConsonantEnd(b, first, n, true) == 0;
    }

    /// <summary><c>*o</c>: the first <paramref name="n"/> letters end consonant, vowel, consonant, the last not w, x or y.</summary>
    private static bool EndsCvc(char[] b, int n)
    {
        if (n == 0 || b[n - 1] is 'w' or 'x' or 'y')
            return false;
        var mask = 0;
        var consonant = false;
        for (var i = 0; i < n; i++)
        {
            consonant = !IsVowel(b[i], consonant);
            mask = (mask << 1) | (consonant ? 1 : 0);
        }
        return (mask & 7) == 5;
    }

    /// <summary><c>*v*</c>: a vowel among the first <paramref name="n"/> letters, a <c>y</c> counting anywhere but first.</summary>
    private static bool HasVowel(char[] b, int n)
    {
        for (var i = 0; i < n; i++)
        {
            if (IsVowel(b[i], i > 0))
                return true;
        }
        return false;
    }

    private static Rule[] Rules(Condition when, params string[] pairs)
    {
        var rules = new Rule[pairs.Length / 2];
        for (var i = 0; i < rules.Length; i++)
            rules[i] = new Rule(pairs[2 * i], pairs[(2 * i) + 1], when);
        return rules;
    }
}
