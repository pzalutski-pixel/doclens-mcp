using FluentAssertions;

namespace DocLensMcp.Tests;

// Ids never change once issued and they sort by issue time, so the order a section was first
// read in needs no timestamp column. 48-bit ms + 80 random bits in
// Crockford base32, always 26 chars behind a 3-letter entity prefix.
public class UlidTests
{
    private const string Crockford = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>A fixed instant so the timestamp half of the id is reproducible.</summary>
    private static readonly DateTimeOffset _at = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void New_HasThePrefixAndThirtyCharacters()
    {
        var id = Ulid.New("unt", _at);

        id.Length.Should().Be(30, "3 prefix chars + '_' + 26 base32 chars");
        id.Should().StartWith("unt_");
        id[3].Should().Be('_');
        Ulid.New("emb", _at).Should().StartWith("emb_");
        Ulid.New("emb", _at).Length.Should().Be(30);
    }

    [Fact]
    public void New_BodyIsCrockfordBase32()
    {
        var body = Ulid.New("emb", _at)[4..];

        body.Length.Should().Be(26);
        body.Should().MatchRegex("^[0-9A-HJKMNP-TV-Z]{26}$");
        // Crockford drops the four ambiguous letters.
        body.Should().NotContainAny("I", "L", "O", "U");
        body.Should().Be(body.ToUpperInvariant());
        body.ToCharArray().Should().OnlyContain(c => Crockford.Contains(c));
    }

    /// <summary>
    /// 1789732800000 in Crockford base32, ten digits: the timestamp half of an
    /// id minted at the instant <see cref="_at"/> holds.
    /// </summary>
    private const string AtPrefix = "01M2T66HG0";

    /// <summary>1789732801000, one second later: 'H','G','0' become 'J','F','8'.</summary>
    private const string OneSecondLaterPrefix = "01M2T66JF8";

    [Fact]
    public void TwoIdsFromTheSameCall_Differ()
    {
        Ulid.New("unt", _at).Should().NotBe(Ulid.New("unt", _at));

        // Even from the very same instant: the timestamp half is identical and the
        // low 80 bits (the last 16 base32 chars) are random.
        var first = Ulid.New("unt", _at);
        var second = Ulid.New("unt", _at);
        first.Should().NotBe(second);
        first[..14].Should().Be("unt_" + AtPrefix);
        second[..14].Should().Be("unt_" + AtPrefix);
        first[14..].Should().NotBe(second[14..]);
    }

    [Fact]
    public void TheFirstTenBodyChars_EncodeTheMillisecondTimestamp()
    {
        // 2026-09-18T12:00:00Z is 1789732800000 ms after the epoch.
        _at.ToUnixTimeMilliseconds().Should().Be(1789732800000);

        // The 48-bit timestamp is the top of the 130-bit base32 number, so the
        // first 10 digits are exactly it and never depend on the random tail.
        var prefix = Ulid.New("unt", _at)[4..14];
        prefix.Should().Be(AtPrefix);

        var decoded = 0L;
        foreach (var c in prefix)
            decoded = decoded * 32 + Crockford.IndexOf(c);
        decoded.Should().Be(1789732800000);
    }

    [Fact]
    public void ALaterTimestamp_SortsAfterAnEarlierOne()
    {
        var earlier = Ulid.New("unt", _at);
        var later = Ulid.New("unt", _at.AddSeconds(1));

        earlier[4..14].Should().Be(AtPrefix);
        later[4..14].Should().Be(OneSecondLaterPrefix);
        string.CompareOrdinal(later, earlier).Should().BePositive();
        string.CompareOrdinal(later[4..14], earlier[4..14]).Should().BePositive(
            "the ordering lives in the timestamp prefix, not in the random tail");
        new[] { later, earlier }.OrderBy(x => x, StringComparer.Ordinal).First().Should().Be(earlier);
    }
}
