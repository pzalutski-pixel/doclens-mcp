using System.Text;

namespace DocLensMcp.Ingestion.Text;

/// <summary>
/// UTF-16 without a byte-order mark, told by where its NULs fall: ASCII text in UTF-16LE is each
/// character's byte then a NUL, in UTF-16BE the NUL first, and a line feed tells the order where the
/// characters' own NULs do not. Text that is UTF-8 holds NULs only where something wrote them, so it is
/// taken for UTF-16 only when they fall as UTF-16's do.
/// </summary>
internal static class Utf16WithoutMark
{
    /// <summary>How many bytes from the start the NUL pattern is looked for in.</summary>
    private const int Sample = 4096;

    /// <summary>The fewest bytes whose NULs say anything about their encoding: "a" and a NUL is as likely UTF-8 with a NUL in it.</summary>
    private const int FewestBytes = 8;

    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// The encoding the bytes' NULs tell, or null when they tell none. The sample (the first
    /// <see cref="Sample"/> bytes, at least <see cref="FewestBytes"/> of them) is read by halves: the
    /// pattern must hold in at least one pair in twenty of each half, so mostly-Cyrillic wide text, whose
    /// Cyrillic shows the pattern only in its spaces and stops, is still wide however short its Latin
    /// opening, while text that begins wide and goes on as UTF-8 is not; at most one pair in twenty may
    /// have the other pattern or UTF-32's two NULs; and the sample must decode as UTF-16 to text, with no
    /// unpaired surrogate and almost no control character but a blank. Line ends outweigh this: when
    /// every line end is a line feed in one order and U+0A00, no character, in the other, the first order
    /// is read, with a pair holding one NUL in either byte as its pattern, since box drawing's ─ (U+2500)
    /// is 0x00 0x25 in UTF-16LE, the other order's pattern.
    /// </summary>
    public static (Encoding? Encoding, string? Thin) Tell(ReadOnlySpan<byte> bytes)
    {
        var sample = bytes[..(Math.Min(bytes.Length, Sample) & ~1)];
        if (sample.Length < FewestBytes)
            return (null, null);
        var half = (sample.Length / 2) & ~1;
        var whole = sample.Length == bytes.Length;
        (bool BigEndian, int Ours)? told = null;
        foreach (var bigEndian in new[] { false, true })
        {
            var (first, second) = (Pattern(sample[..half], bigEndian), Pattern(sample[half..], bigEndian));
            if ((first.Stray + second.Stray) * 20 > sample.Length / 2 || first.Ours * 20 < half / 2 || second.Ours * 20 < (sample.Length - half) / 2
                || !ReadsAsText(sample, bigEndian, whole))
                continue;
            told = (bigEndian, first.Ours + second.Ours);
            break;
        }
        var byLineEnds = false;
        if (LineEnds(sample) is { } order && order != told?.BigEndian && OneNulPattern(sample, half, order, whole) is { } ones)
            (told, byLineEnds) = ((order, ones), told == null);
        return told is { } found ? Read(sample, found.BigEndian, found.Ours, whole, byLineEnds) : (null, null);
    }

    /// <summary>
    /// The sample read in <paramref name="bigEndian"/> order, told by <paramref name="ours"/> of its byte
    /// pairs. When those are fewer than half the pairs, the bytes read as UTF-8 text too, and fewer than
    /// nine in ten pairs outside the pattern have a high byte that is a blank to UTF-8, the choice rests
    /// on thin evidence and comes with a sentence saying so: wide text in another block that reads as
    /// UTF-8, as a box of U+2550 to U+257F with letters in it does, is read as written with that
    /// sentence. Told <paramref name="byLineEnds"/> alone, with neither order's NUL pattern holding,
    /// bytes that read as UTF-8 too say so as well, unless the text is the box drawing the line-end rule
    /// exists for: all but one character in twenty in U+0001 to U+00FF or box drawing, since more of
    /// anything else is what UTF-8 with NULs in it holds.
    /// </summary>
    private static (Encoding Encoding, string? Thin) Read(ReadOnlySpan<byte> sample, bool bigEndian, int ours, bool whole, bool byLineEnds)
    {
        var encoding = new UnicodeEncoding(bigEndian, byteOrderMark: false);
        var pairs = sample.Length / 2;
        if (!ReadsAsUtf8(sample, whole))
            return (encoding, null);
        if (byLineEnds && !LatinOrBoxDrawing(sample, bigEndian))
            return (encoding, $"read as {encoding.WebName} by its line feeds, though its NULs fall as neither byte order's do "
                              + "and the bytes read as UTF-8 too; it may be UTF-8 with NULs in it");
        return (encoding, ours * 2 < pairs && !BlanksToUtf8(sample, bigEndian)
            ? $"read as {encoding.WebName} by its NULs, which fall as UTF-16's do in only {ours} of the first {pairs} byte pairs, "
              + "though the bytes read as UTF-8 too; it may be UTF-8 with NULs in it"
            : null);
    }

    /// <summary>
    /// Whether all but at most one in twenty byte pairs, read in <paramref name="bigEndian"/> order, have
    /// a NUL high byte (a character of U+0001 to U+00FF) or are box drawing, U+2500 to U+25FF with high
    /// byte 0x25: the rules and boxes of ─ with letters in them that the line-end rule reads, a ’ or a —
    /// among them. ─ is the one character here with a NUL low byte; a pair that holds no NUL and is no
    /// box drawing, as "ab" read as 扡, is what UTF-8 with NULs in it holds, as is a pair of two NULs,
    /// and more than one in twenty of them means such UTF-8.
    /// </summary>
    private static bool LatinOrBoxDrawing(ReadOnlySpan<byte> sample, bool bigEndian)
    {
        int pairs = 0, other = 0;
        for (var i = 0; i + 1 < sample.Length; i += 2)
        {
            var (high, low) = bigEndian ? (sample[i], sample[i + 1]) : (sample[i + 1], sample[i]);
            pairs++;
            other += high != 0x25 && (high != 0 || low == 0) ? 1 : 0;
        }
        return other * 20 <= pairs;
    }

    /// <summary>
    /// The byte order the sample's line ends tell, or null when they tell
    /// none: every 0x0A byte of the sample stands in a pair that one order
    /// reads as a line feed and the other as U+0A00, and all of them are the
    /// same order's line feeds. A 0x0A byte anywhere else — in a Gurmukhi
    /// letter, in CJK, in UTF-8 whose line feeds fall at both offsets — tells
    /// nothing.
    /// </summary>
    private static bool? LineEnds(ReadOnlySpan<byte> sample)
    {
        int little = 0, big = 0;
        for (var i = 0; i + 1 < sample.Length; i += 2)
        {
            if (sample[i] == 0x0A && sample[i + 1] == 0)
                little++;
            else if (sample[i] == 0 && sample[i + 1] == 0x0A)
                big++;
            else if (sample[i] == 0x0A || sample[i + 1] == 0x0A)
                return null;
        }
        return (little, big) switch
        {
            ( > 0, 0) => false,
            (0, > 0) => true,
            _ => null
        };
    }

    /// <summary>
    /// How many byte pairs have one NUL, in either byte, when the pattern so
    /// counted holds — in one pair of twenty of each half, UTF-32's two NULs
    /// in at most one pair of twenty — and the sample decodes in
    /// <paramref name="bigEndian"/> order to text; null otherwise.
    /// </summary>
    private static int? OneNulPattern(ReadOnlySpan<byte> sample, int half, bool bigEndian, bool whole)
    {
        var (first, second) = (OneNul(sample[..half]), OneNul(sample[half..]));
        return first.One * 20 >= half / 2 && second.One * 20 >= (sample.Length - half) / 2 && (first.Two + second.Two) * 20 <= sample.Length / 2
               && ReadsAsText(sample, bigEndian, whole)
            ? first.One + second.One
            : null;
    }

    /// <summary>How many byte pairs of a stretch have one NUL, in either byte, and how many two.</summary>
    private static (int One, int Two) OneNul(ReadOnlySpan<byte> stretch)
    {
        int one = 0, two = 0;
        for (var i = 0; i + 1 < stretch.Length; i += 2)
        {
            one += (stretch[i] == 0) != (stretch[i + 1] == 0) ? 1 : 0;
            two += stretch[i] == 0 && stretch[i + 1] == 0 ? 1 : 0;
        }
        return (one, two);
    }

    /// <summary>
    /// Whether the sample reads as UTF-8 text as well, its NULs aside: valid UTF-8 but for a sequence the
    /// sample's end cut, and a control character other than a NUL, a tab, a line end or a form feed in at
    /// most one character in twenty. Wide text in most scripts but Latin does not: its letters' high
    /// bytes are control characters to UTF-8, 0x04 for Cyrillic.
    /// </summary>
    private static bool ReadsAsUtf8(ReadOnlySpan<byte> sample, bool whole)
    {
        try
        {
            _strictUtf8.GetDecoder().GetCharCount(sample, flush: whole);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
        int characters = 0, controls = 0;
        foreach (var b in sample)
        {
            // A continuation byte is part of the character before it, and never a control character.
            characters += (b & 0xC0) == 0x80 ? 0 : 1;
            controls += b == 0x7F || (b is > 0 and < 0x20 and not (0x09 or 0x0A or 0x0C or 0x0D)) ? 1 : 0;
        }
        return controls * 20 <= characters;
    }

    /// <summary>
    /// Whether at least nine in ten byte pairs outside the NUL pattern have a high byte that is a blank
    /// to UTF-8, from a block whose wide text also reads as UTF-8: 0x09 Devanagari and Bengali, a tab;
    /// 0x0A Gurmukhi and Gujarati, a line feed; 0x0C Telugu and Kannada, a form feed; 0x0D Malayalam and
    /// Sinhala, a carriage return. Text in those scripts written as UTF-16 does; UTF-8 with NULs in it
    /// does not, its pairs' high bytes being whatever letters, digits, blanks and marks stand there.
    /// </summary>
    private static bool BlanksToUtf8(ReadOnlySpan<byte> sample, bool bigEndian)
    {
        int outside = 0, blanks = 0;
        for (var i = 0; i + 1 < sample.Length; i += 2)
        {
            var (high, low) = bigEndian ? (sample[i], sample[i + 1]) : (sample[i + 1], sample[i]);
            if (high == 0 && low != 0)
                continue;
            outside++;
            blanks += high is 0x09 or 0x0A or 0x0C or 0x0D ? 1 : 0;
        }
        return blanks * 10 >= outside * 9;
    }

    /// <summary>How many byte pairs of a stretch have the pattern, and how many the other one or UTF-32's two NULs.</summary>
    private static (int Ours, int Stray) Pattern(ReadOnlySpan<byte> stretch, bool bigEndian)
    {
        int ours = 0, stray = 0;
        for (var i = 0; i + 1 < stretch.Length; i += 2)
        {
            var (high, low) = bigEndian ? (stretch[i], stretch[i + 1]) : (stretch[i + 1], stretch[i]);
            if (high == 0 && low != 0)
                ours++;
            else if (low == 0)
                stray++;
        }
        return (ours, stray);
    }

    /// <summary>
    /// Whether the sample decodes as UTF-16 to text: every surrogate beside its
    /// partner, but a high one the sample's end cut from its low one, and a
    /// control character other than a tab, a line end or a form feed in at
    /// most one character of twenty.
    /// </summary>
    private static bool ReadsAsText(ReadOnlySpan<byte> sample, bool bigEndian, bool whole)
    {
        var count = sample.Length / 2;
        var controls = 0;
        for (var i = 0; i < count; i++)
        {
            var c = (char)(bigEndian ? sample[2 * i] << 8 | sample[2 * i + 1] : sample[2 * i + 1] << 8 | sample[2 * i]);
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < count)
                {
                    var next = (char)(bigEndian ? sample[2 * i + 2] << 8 | sample[2 * i + 3] : sample[2 * i + 3] << 8 | sample[2 * i + 2]);
                    if (!char.IsLowSurrogate(next))
                        return false;
                    i++;
                }
                else if (whole)
                {
                    return false;
                }
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
            else if (char.IsControl(c) && c is not ('\t' or '\n' or '\r' or '\f'))
            {
                controls++;
            }
        }
        return controls * 20 <= count;
    }
}
