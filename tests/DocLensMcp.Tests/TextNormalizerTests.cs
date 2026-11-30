using FluentAssertions;

namespace DocLensMcp.Tests;

// The canonical-text contract. Every case locks the exact
// normalized string, so a change to the trimming or blank-line policy fails
// here rather than silently re-hashing every unit in every corpus.
public class TextNormalizerTests
{
    [Fact]
    public void LeadingBom_IsStripped()
    {
        TextNormalizer.Normalize("﻿# Job Scheduler").Should().Be("# Job Scheduler");
        // Only a leading BOM goes; U+FEFF elsewhere is ordinary content and NFC does not touch it.
        TextNormalizer.Normalize("alpha﻿beta").Should().Be("alpha﻿beta");
    }

    [Fact]
    public void DecomposedAndPrecomposed_NormalizeToTheSameNfcString()
    {
        var decomposed = TextNormalizer.Normalize("café"); // "cafe" + COMBINING ACUTE ACCENT
        var precomposed = TextNormalizer.Normalize("café");      // "café"
        decomposed.Should().Be("café");
        decomposed.Should().Be(precomposed);
        decomposed.Length.Should().Be(4, "NFC folds 'e' + U+0301 into the single char U+00E9");
    }

    [Fact]
    public void DecomposedAndPrecomposed_HashIdentically()
    {
        // SHA-256 of the UTF-8 bytes C3 A9 (NFC "é"), computed outside doclens.
        const string sha256OfNfcEAcute = "4a99557e4033c3539de2eb65472017cad5f9557f7a0625a09f1c3f6e2ba69c4c";
        ContentHash.Of(TextNormalizer.Normalize("é")).Should().Be(sha256OfNfcEAcute);
        ContentHash.Of(TextNormalizer.Normalize("é")).Should().Be(sha256OfNfcEAcute);
    }

    [Fact]
    public void CrlfAndLoneCr_BecomeLf()
    {
        TextNormalizer.Normalize("a\r\nb\rc\nd").Should().Be("a\nb\nc\nd");
        TextNormalizer.Normalize("a\r\n\r\nb").Should().Be("a\n\nb", "a CRLF blank line is still one blank line");
        TextNormalizer.Normalize("a\r\nb").Should().NotContain("\r");
    }

    [Fact]
    public void TrailingSpacesAndTabs_AreStrippedPerLine()
    {
        TextNormalizer.Normalize("a   \nb\t\t\nc \t ").Should().Be("a\nb\nc");
        // Leading whitespace is content: list and code indentation survives.
        TextNormalizer.Normalize("    indented   \n").Should().Be("    indented");
        // Inner whitespace is content too: only the tail of a line is trimmed.
        TextNormalizer.Normalize("Body\ttext\t").Should().Be("Body\ttext");
    }

    [Fact]
    public void RunsOfBlankLines_CollapseToExactlyOne()
    {
        TextNormalizer.Normalize("a\n\n\n\n\nb").Should().Be("a\n\nb");
        TextNormalizer.Normalize("a\n\nb").Should().Be("a\n\nb", "a single blank line is already canonical");
        TextNormalizer.Normalize("a\nb").Should().Be("a\nb", "adjacent lines stay adjacent");
        // Lines holding only spaces or tabs count as blank.
        TextNormalizer.Normalize("a\n   \n\t\nb").Should().Be("a\n\nb");
    }

    [Fact]
    public void LeadingAndTrailingBlankLines_AreRemoved()
    {
        TextNormalizer.Normalize("\n\n  \nalpha\n\n\n").Should().Be("alpha");
        TextNormalizer.Normalize("\n\n\n").Should().Be("", "a document of nothing but blank lines normalizes away");
        TextNormalizer.Normalize("   \n\t").Should().Be("");
    }

    [Fact]
    public void EmptyInput_StaysEmpty()
    {
        TextNormalizer.Normalize("").Should().Be("");
        TextNormalizer.Normalize("﻿").Should().Be("", "a file that is only a BOM has no content");
    }

    [Fact]
    public void Normalize_IsIdempotent()
    {
        const string messy = "﻿# Title \r\n\r\n\r\nBody\ttext\t\r\n\r\n";
        var once = TextNormalizer.Normalize(messy);
        once.Should().Be("# Title\n\nBody\ttext");
        TextNormalizer.Normalize(once).Should().Be(once);
    }
}
