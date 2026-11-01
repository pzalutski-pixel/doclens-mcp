using FluentAssertions;

namespace DocLensMcp.Tests;

// Sync tells what changed by these hashes: a source's bytes or a section's text
// that hashes as before is kept, and one that hashes differently is ingested
// again. Every expected digest below is a SHA-256 vector computed outside doclens.
public class ContentHashTests
{
    private const string Sha256OfEmpty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    [Fact]
    public void KnownVector_TheEmptyString()
    {
        ContentHash.Of("").Should().Be(Sha256OfEmpty);
    }

    [Fact]
    public void KnownVector_SingleLetterA()
    {
        ContentHash.Of("a").Should().Be("ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb");
    }

    [Fact]
    public void Hash_Is64LowercaseHexChars()
    {
        var hash = ContentHash.Of("Each worker runs one job at a time.");
        hash.Length.Should().Be(64, "SHA-256 is 32 bytes and hex doubles it");
        hash.Should().MatchRegex("^[0-9a-f]{64}$");
        hash.Should().Be(hash.ToLowerInvariant(), "the hex is lowercase");
    }

    [Fact]
    public void LineEndings_DoNotChangeTheHashOnceNormalized()
    {
        // SHA-256 of the UTF-8 bytes of "a\nb" (61 0A 62), computed outside doclens.
        const string sha256OfANewlineB = "7e18f737311b2dc3b2f269dd78396b0351f14fb66efa879f768cb23181883c78";
        ContentHash.Of(TextNormalizer.Normalize("a\r\nb\r\n")).Should().Be(sha256OfANewlineB);
        ContentHash.Of(TextNormalizer.Normalize("a\nb")).Should().Be(sha256OfANewlineB);
        ContentHash.Of(TextNormalizer.Normalize("a\rb")).Should().Be(sha256OfANewlineB);
    }

    [Fact]
    public void DifferentText_DifferentHash()
    {
        // The one-word edit IngestionPipelineTests plants must move the hash. Both digests
        // are SHA-256 over the UTF-8 sentence, computed outside doclens.
        var before = ContentHash.Of("A failed step is retried at most three times.");
        var after = ContentHash.Of("A failed step is retried at most five times.");

        before.Should().Be("5d749a4c235b13f1b4878e862e7d6ac04fd8af50bdd866e00f046418be75c2e5");
        after.Should().Be("f9460c6ceac3023fbd88ee9400d36b0da5862c598aba4d660a73740cd4686e98");
        before.Should().NotBe(after);
    }

    [Fact]
    public void SameText_SameHashEveryCall()
    {
        // SHA-256 of "Reordering never cancels a running step.", computed outside doclens.
        const string expected = "bc6a44dd06f3f39cb1d3429d5b5aeedbf3207ec1ab5f8388c5c693b22587b84b";

        ContentHash.Of("Reordering never cancels a running step.").Should().Be(expected);
        ContentHash.Of("Reordering never cancels a running step.").Should().Be(expected);
    }

    /// <summary>
    /// A source's bytes are hashed as they are: "Caf" and the byte 0xE9, which UTF-8 cannot
    /// read, and "Caf" and a U+FFFD written as UTF-8 read as the same text and are two different
    /// sources. Both digests are SHA-256 over the bytes, computed outside doclens.
    /// </summary>
    [Fact]
    public void Bytes_AreHashedAsTheyAre_SoTwoThatReadAlikeHashApart()
    {
        ContentHash.Of("a"u8).Should().Be(ContentHash.Of("a"), "text is hashed over its UTF-8 bytes");
        ContentHash.Of([.. "Caf"u8, 0xE9]).Should().Be("e134988854e6583f063fc0e9aefa55da3b20ab8d55413a6808f315789d73c1f5");
        ContentHash.Of("Caf\uFFFD"u8).Should().Be("e908563323e86dafa580038c5d5f0716afd2a4daf3d07be4ceb63a510c5f3fae");
    }
}
