using FluentAssertions;

namespace DocLensMcp.Tests;

// On Windows real-time antivirus scanning or the search indexer can hold a
// file written a moment ago for longer than half a second while the whole
// suite writes thousands of them, and a failed delete fails whichever test the
// fixture belongs to. A fixture's delete waits out a lock that goes away, and
// still reports one that does not.
public sealed class FixtureCleanupTests
{
    /// <summary>
    /// A lock that lasts longer than half a second and then goes away — as a
    /// scanner's does — does not fail the test the fixture belongs to.
    /// </summary>
    [Fact]
    public async Task AFileHeldForASecondAndAHalf_DoesNotFailTheFixturesDelete()
    {
        var corpus = TestCorpus.Copy();
        var held = new FileStream(Path.Combine(corpus.Root, "held.md"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Delay(TimeSpan.FromSeconds(1.5)).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);

        var delete = () => corpus.Dispose();

        delete.Should().NotThrow("a lock that goes away is waited out");
        await release;
        Directory.Exists(corpus.Root).Should().BeFalse();
    }

    /// <summary>
    /// A file somebody keeps open — a store a test forgot to dispose — is still
    /// reported, so a leaked open corpus never hides behind the wait. Windows
    /// only: elsewhere an open file does not stop its directory's deletion.
    /// </summary>
    [Fact]
    public void AFileHeldForGood_IsStillReported()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var corpus = TestCorpus.Copy();
        using (new FileStream(Path.Combine(corpus.Root, "held.md"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var delete = () => corpus.Dispose();
            delete.Should().Throw<IOException>().WithMessage("*could not be deleted*");
        }
        corpus.Dispose();
    }
}
