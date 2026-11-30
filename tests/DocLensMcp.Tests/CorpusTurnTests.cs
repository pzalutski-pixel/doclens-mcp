using FluentAssertions;

namespace DocLensMcp.Tests;

// The corpus turn is the one way in to the open corpus: a tool call and the startup load each hold it
// from their first read to their answer, so none of them interleaves with another.
public sealed class CorpusTurnTests
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(30);

    /// <summary>The turn is taken in the order it is asked for, and a taker that gives up waiting passes it on.</summary>
    [Fact]
    public async Task TheTurn_IsTakenInOrder_AndAGivenUpWaitPassesItOn()
    {
        var turn = new CorpusTurn();
        var first = await turn.TakeAsync(CancellationToken.None);
        using var giveUp = new CancellationTokenSource();
        var gaveUp = turn.TakeAsync(giveUp.Token);
        var third = turn.TakeAsync(CancellationToken.None);

        await Task.Delay(TimeSpan.FromMilliseconds(50));
        gaveUp.IsCompleted.Should().BeFalse("the first taker holds the turn");
        await giveUp.CancelAsync();
        var cancelled = () => gaveUp.WaitAsync(_bound);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
        third.IsCompleted.Should().BeFalse("the turn is still the first taker's");

        first.Dispose();
        (await third.WaitAsync(_bound)).Dispose();
        (await turn.TakeAsync(CancellationToken.None).WaitAsync(_bound)).Dispose();
    }
}
