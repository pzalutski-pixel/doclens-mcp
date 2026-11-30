using FluentAssertions;

namespace DocLensMcp.Tests;

// A call's bound travels with the call, and is not a bound a service holds for "the call being
// served". A widening that meets the call running out names the limit that expired: a clock
// reading that runs the call's 30 s out inside the widening cancels the call at its own limit,
// never while it says Limit=600 and names the rule that widened it, which would name the wrong setting.
public sealed class CallBudgetTests
{
    /// <summary>
    /// A clock the test moves by one jump, taken on the next reading of it:
    /// every timer due by then runs, on the reader's thread, before the
    /// reading returns.
    /// </summary>
    private sealed class JumpClock : TimeProvider
    {
        private readonly List<Jumping> _timers = new();
        private long _ticks;

        /// <summary>How far the next reading moves the clock.</summary>
        public TimeSpan? NextReadingJumps { get; set; }

        public override long GetTimestamp()
        {
            if (NextReadingJumps is { } by)
            {
                NextReadingJumps = null;
                _ticks += (long)(by.TotalSeconds * TimestampFrequency);
                foreach (var due in _timers.Where(t => t.DueAt <= _ticks).ToList())
                    due.Fire();
            }
            return _ticks;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Jumping(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        private sealed class Jumping(JumpClock clock, TimerCallback callback, object? state) : ITimer
        {
            public long DueAt { get; private set; } = long.MaxValue;

            public void Fire()
            {
                clock._timers.Remove(this);
                callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                clock._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan)
                    return true;
                DueAt = clock._ticks + (long)(dueTime.TotalSeconds * clock.TimestampFrequency);
                clock._timers.Add(this);
                return true;
            }

            public void Dispose() => clock._timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>
    /// A race: the widening reads the clock, and the reading runs the call's
    /// thirty seconds out. The call runs out at its own limit, and says so, not
    /// that it was widened to six hundred (Limit=600, WidenedBy=MostOfTheListing).
    /// </summary>
    [Fact]
    public void AWideningThatMeetsTheCallRunningOut_NamesTheLimitThatExpired()
    {
        var clock = new JumpClock();
        using var budget = new CallBudget(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(600), clock);
        clock.NextReadingJumps = TimeSpan.FromSeconds(31);

        budget.WidenToLoad(LoadsWork.MostOfTheListing);

        budget.Token.IsCancellationRequested.Should().BeTrue("the call's thirty seconds ran out before it was widened");
        budget.RanOut.Should().BeTrue();
        budget.Limit.Should().Be(TimeSpan.FromSeconds(30));
        budget.WidenedBy.Should().BeNull();
    }

    /// <summary>A call widened in time runs on under the load's bound, counted from when the call began, and runs out at it.</summary>
    [Fact]
    public void AWidenedCall_RunsOutAtTheLoadsBound_FromWhenItBegan()
    {
        var clock = new JumpClock();
        using var budget = new CallBudget(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(600), clock);
        clock.NextReadingJumps = TimeSpan.FromSeconds(20);
        budget.WidenToLoad(LoadsWork.MostOfTheListing);

        clock.NextReadingJumps = TimeSpan.FromSeconds(570);
        clock.GetTimestamp();
        budget.Token.IsCancellationRequested.Should().BeFalse("590 seconds is inside the load's 600");
        clock.NextReadingJumps = TimeSpan.FromSeconds(10);
        clock.GetTimestamp();

        budget.Token.IsCancellationRequested.Should().BeTrue();
        budget.Limit.Should().Be(TimeSpan.FromSeconds(600));
        budget.WidenedBy.Should().Be(LoadsWork.MostOfTheListing);
    }

    /// <summary>
    /// A clock whose timers go on firing after they are disposed, as a
    /// callback a thread pool already queued does: the one the test fires is
    /// the one it names.
    /// </summary>
    private sealed class LateClock : TimeProvider
    {
        public List<Action> Timers { get; } = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timers.Add(() => callback(state));
            return new ManualTimeProvider().CreateTimer(_ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// The timer of the call's own thirty seconds, firing late after the call
    /// was widened, cancels nothing: it is not the current arming. The widened
    /// bound's timer is, and running it out names the load's limit.
    /// </summary>
    [Fact]
    public void TheCallsOwnTimer_FiringLateAfterAWidening_CancelsNothing()
    {
        var clock = new LateClock();
        using var budget = new CallBudget(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(600), clock);
        budget.WidenToLoad(LoadsWork.MostOfTheListing);
        clock.Timers.Should().HaveCount(2);

        clock.Timers[0]();
        budget.Token.IsCancellationRequested.Should().BeFalse();
        clock.Timers[1]();

        budget.Token.IsCancellationRequested.Should().BeTrue();
        budget.Limit.Should().Be(TimeSpan.FromSeconds(600), "the limit that ran out is the widened one");
        budget.WidenedBy.Should().Be(LoadsWork.MostOfTheListing);
    }

    /// <summary>A call keeps the rule that widened it first, which its timeout names; a later rule widens nothing.</summary>
    [Fact]
    public void AWidenedCall_KeepsTheRuleThatWidenedIt()
    {
        var clock = new JumpClock();
        using var budget = new CallBudget(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(600), clock);
        budget.WidenedBy.Should().BeNull();

        budget.WidenToLoad(LoadsWork.MoreThanACallsShare);
        budget.WidenToLoad(LoadsWork.MostOfTheListing);

        budget.WidenedBy.Should().Be(LoadsWork.MoreThanACallsShare);
    }

    /// <summary>No service holds a current call: two budgets are two calls, and widening one leaves the other as it is.</summary>
    [Fact]
    public void TwoBudgets_AreTwoCalls()
    {
        var clock = new JumpClock();
        using var first = new CallBudget(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(600), clock);
        using var second = new CallBudget(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(600), clock);

        first.WidenToLoad(LoadsWork.MostOfTheListing);

        first.WidenedBy.Should().Be(LoadsWork.MostOfTheListing);
        second.WidenedBy.Should().BeNull();
        second.Limit.Should().Be(TimeSpan.FromSeconds(30));
    }
}
