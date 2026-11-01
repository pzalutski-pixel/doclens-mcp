using FluentAssertions;

namespace DocLensMcp.Tests.Mcp;

// A test waits on a child process for a bounded time only. Without a bound, a stuck doclens server,
// or a stuck platform tool that makes links or denies permissions, can hold a full run for hours
// with the test host idle. Every wait on a child process has a bound, the wait after a kill
// included, and BoundedWaitTests refuses one that has none.
public sealed class ServerProcessTests
{
    /// <summary>
    /// A server whose input is never closed never exits; waiting for it ends
    /// at the bound, kills it, and says so — it does not wait for ever.
    /// </summary>
    [Fact]
    public async Task AServerThatDoesNotExit_IsKilledAtTheBound_AndTheWaitSaysSo()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        using var server = new ServerProcess(null, corpus.DataDir);

        var wait = () => server.ExitWithinAsync(TimeSpan.FromSeconds(1));

        (await wait.Should().ThrowAsync<TimeoutException>()).WithMessage("the doclens server did not exit within 1 s and was killed*");
    }
}
