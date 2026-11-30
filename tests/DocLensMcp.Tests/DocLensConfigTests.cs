using FluentAssertions;

namespace DocLensMcp.Tests;

// How the DOCLENS_* settings are parsed. Tests never mutate the process environment, which every
// test shares, so these exercise the pure parsers and the record defaults directly; FromEnvironment
// only wires them.
public class DocLensConfigTests
{
    [Theory]
    [InlineData("42", 42)]
    [InlineData("1", 1)]
    [InlineData("0", 7)]
    [InlineData("-1", 7)]
    [InlineData("abc", 7)]
    [InlineData("", 7)]
    [InlineData(null, 7)]
    public void ParsePositiveInt_KeepsOnlyPositiveNumbers(string? configured, int expected)
    {
        SettingParsers.ParsePositiveInt(configured, 7, "DOCLENS_MAX_RESULTS", new List<string>()).Should().Be(expected);
    }

    [Fact]
    public void ParsePositiveInt_UsesTheFallbackItWasGiven()
    {
        var warnings = new List<string>();

        SettingParsers.ParsePositiveInt(null, 30, "DOCLENS_TIMEOUT_SECONDS", warnings).Should().Be(30);
        SettingParsers.ParsePositiveInt(null, 300, "DOCLENS_LOAD_TIMEOUT_SECONDS", warnings).Should().Be(300);
        SettingParsers.ParsePositiveInt("0", 50, "DOCLENS_MAX_RESULTS", warnings).Should().Be(50, "zero results is never what the caller meant");
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("True", true)]
    [InlineData(" true ", true)]
    [InlineData("1", true)]
    [InlineData(" 1 ", true)]
    [InlineData("yes", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ParseBool_AcceptsOnlyTrueAndOne(string? configured, bool expected)
    {
        SettingParsers.ParseBool(configured).Should().Be(expected);
    }

    // The case names travel as strings because a public xUnit theory method
    // cannot take an internal enum; the assertion is still on the enum value.
    [Theory]
    [InlineData("manual", nameof(SyncMode.Manual))]
    [InlineData("MANUAL", nameof(SyncMode.Manual))]
    [InlineData(" manual ", nameof(SyncMode.Manual))]
    [InlineData("strict", nameof(SyncMode.Strict))]
    [InlineData("bogus", nameof(SyncMode.Strict))]
    [InlineData("", nameof(SyncMode.Strict))]
    [InlineData(null, nameof(SyncMode.Strict))]
    public void ParseSyncMode_FallsBackToStrict(string? configured, string expected)
    {
        SettingParsers.ParseSyncMode(configured).Should().Be(Enum.Parse<SyncMode>(expected));
    }

    [Fact]
    public void Defaults_AreTheDocumentedOnes()
    {
        var config = new DocLensConfig();

        config.Sync.Should().Be(SyncMode.Strict);
        config.TimeoutSeconds.Should().Be(30);
        config.LogLevel.Should().Be("Information");
        config.MaxResults.Should().Be(50);
        config.AbsolutePaths.Should().BeFalse();
        config.CorpusPath.Should().BeNull();
        config.DataDir.Should().BeNull();
        config.OneServerPerClient.Should().BeTrue();
    }

    /// <summary>
    /// DOCLENS_ONE_SERVER_PER_CLIENT is a switch, on unless it says off, in any case; a word it does not take keeps it on
    /// and says so.
    /// </summary>
    [Theory]
    [InlineData(null, true, null)]
    [InlineData("on", true, null)]
    [InlineData(" ON ", true, null)]
    [InlineData("off", false, null)]
    [InlineData("Off", false, null)]
    [InlineData("false", true, "DOCLENS_ONE_SERVER_PER_CLIENT='false' is not one of on, off; using on")]
    public void OneServerPerClient_IsOnUnlessSetOff_AndAWordItDoesNotTakeKeepsItOn(string? configured, bool expected, string? warning)
    {
        var config = DocLensConfig.Read(n => n == "DOCLENS_ONE_SERVER_PER_CLIENT" ? configured : null);

        config.OneServerPerClient.Should().Be(expected);
        config.ConfigWarnings.Should().Equal(warning == null ? Array.Empty<string>() : new[] { warning });
    }

    [Fact]
    public void SyncName_IsTheWireSpelling()
    {
        new DocLensConfig().SyncName.Should().Be("strict");
        new DocLensConfig { Sync = SyncMode.Strict }.SyncName.Should().Be("strict");
        new DocLensConfig { Sync = SyncMode.Manual }.SyncName.Should().Be("manual");
    }

    [Fact]
    public void With_ChangesOnlyTheNamedSetting()
    {
        var config = new DocLensConfig() with { MaxResults = 5, DataDir = "/tmp/doclens-x" };

        config.MaxResults.Should().Be(5);
        config.DataDir.Should().Be("/tmp/doclens-x");
        config.TimeoutSeconds.Should().Be(30, "the other defaults are untouched");
        config.Sync.Should().Be(SyncMode.Strict);
        config.LogLevel.Should().Be("Information");
    }

    /// <summary>
    /// A seconds setting past a day is a warning and runs at a day. 4,294,968 seconds is past the
    /// longest delay a timer accepts, and a call bounded by it would fail with INTERNAL_ERROR
    /// ("Specified argument was out of the range of valid values. (Parameter 'delay')"), so no value
    /// a user can set reaches a timer that throws.
    /// </summary>
    [Theory]
    [InlineData("DOCLENS_TIMEOUT_SECONDS", "4294968")]
    [InlineData("DOCLENS_LOAD_TIMEOUT_SECONDS", "4294968")]
    [InlineData("DOCLENS_LOAD_TIMEOUT_SECONDS", "2147483647")]
    public void ASecondsSettingPastADay_IsAWarning_AndRunsAtADay(string name, string configured)
    {
        var config = DocLensConfig.Read(n => n == name ? configured : null);
        var seconds = name == "DOCLENS_TIMEOUT_SECONDS" ? config.TimeoutSeconds : config.LoadTimeoutSeconds;

        seconds.Should().Be(86400);
        config.ConfigWarnings.Should().Equal($"{name}='{configured}' is more than 86400 seconds; using 86400");
        using (TimeProvider.System.CreateTimer(_ => { }, null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan))
        {
        }
    }

    /// <summary>A day itself is a value a user may set, and no warning.</summary>
    [Fact]
    public void ASecondsSettingOfADay_IsKept()
    {
        var config = DocLensConfig.Read(n => n is "DOCLENS_TIMEOUT_SECONDS" or "DOCLENS_LOAD_TIMEOUT_SECONDS" ? "86400" : null);

        config.TimeoutSeconds.Should().Be(86400);
        config.LoadTimeoutSeconds.Should().Be(86400);
        config.ConfigWarnings.Should().BeEmpty();
    }
}
