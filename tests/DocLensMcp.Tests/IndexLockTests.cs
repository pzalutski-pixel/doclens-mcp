using DocLensMcp.Tests.Mcp;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// A load that meets the sweep waits, then says so. The sweep holds an index's lock alone while it
// decides whether to delete it; a load that opens the index then does not fail with the sharing
// violation as INTERNAL_ERROR, but waits a few seconds on the one clock and then fails with a
// stated error that names the lock.
public sealed class IndexLockTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private const string Build = "1.0.0/aaaa";

    private string IndexFile => DataDirectory.IndexFile(DataDirectory.Resolve(_handbook.DataDir),
        DataDirectory.CorpusIdFor(Path.GetFullPath(_handbook.Root)), Build, PieceSizing.Approximate.Cut);

    /// <summary>
    /// A clock on which time passes only by the short timers made on it: one
    /// due within a second runs at once and moves the clock on by its due
    /// time, and a longer one — a call's bound — never runs. <see cref="OnTimer"/>
    /// is told how many short timers have run.
    /// </summary>
    private sealed class SteppingClock : TimeProvider
    {
        private long _ticks;
        private int _timers;

        public Action<int>? OnTimer { get; init; }

        public TimeSpan Elapsed => TimeSpan.FromSeconds((double)Interlocked.Read(ref _ticks) / TimestampFrequency);

        public override DateTimeOffset GetUtcNow() => TestCorpus.FixedNow;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime >= TimeSpan.Zero && dueTime <= TimeSpan.FromSeconds(1))
            {
                Interlocked.Add(ref _ticks, (long)(dueTime.TotalSeconds * TimestampFrequency));
                OnTimer?.Invoke(Interlocked.Increment(ref _timers));
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
            return new Idle();
        }

        private sealed class Idle : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private async Task<JObject> LoadAsync(SteppingClock clock)
    {
        var config = _handbook.Config with { Build = Build };
        using var tools = new TestTools(config, time: clock);
        using var server = Composition.ServerForTests(config, tools: tools.ToolSet, toolCallTimeout: TimeSpan.FromSeconds(60), time: clock);
        return await new McpHarnessOps(server).CallToolAsync("load_corpus", new JObject { ["corpusPath"] = _handbook.Root });
    }

    /// <summary>
    /// The sweep holds the lock alone and a load of the same build opens the index: the load waits a
    /// few seconds on the one clock, then fails naming the lock and why it is held.
    /// </summary>
    [Fact]
    public async Task ALoadThatMeetsTheSweep_Waits_ThenSaysWhichLockHeldIt()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IndexFile)!);
        using var sweep = IndexLock.TakeAlone(IndexFile);
        sweep.Should().NotBeNull();
        var clock = new SteppingClock();

        var answer = await LoadAsync(clock);

        answer["success"]!.Value<bool>().Should().BeFalse();
        answer["error"]!["code"]!.Value<string>().Should().Be(ErrorCodes.IndexLocked, $"a held index is a stated error, never INTERNAL_ERROR: {answer}");
        answer["error"]!["message"]!.Value<string>().Should().Contain(CorpusLocation.Slashes(IndexFile + IndexLock.Suffix))
            .And.Contain("held by another doclens process");
        clock.Elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(5), "the load waited a few seconds on the one clock first");
    }

    /// <summary>
    /// Only a sharing violation is a lock another process holds. Any other failure to open the lock,
    /// here a file name longer than a file system allows, fails at once with its own error and is
    /// never waited on or reported as held by another doclens process.
    /// </summary>
    [Fact]
    public void AnIoErrorThatIsNoSharingViolation_IsStatedAsItself_AtOnce()
    {
        var directory = Path.GetDirectoryName(IndexFile)!;
        Directory.CreateDirectory(directory);
        var clock = new SteppingClock();

        var act = () => IndexLock.Keep(Path.Combine(directory, new string('x', 300) + ".db"), clock, CancellationToken.None);

        var thrown = act.Should().Throw<IOException>().Which;
        thrown.Should().NotBeOfType<IndexLockHeldException>($"an error no wait can end is no held lock: {thrown}");
        thrown.Message.Should().NotContain("held by another doclens process");
        clock.Elapsed.Should().Be(TimeSpan.Zero, "an error no wait can end is not waited on");
    }

    /// <summary>A sweep that lets the lock go while the load waits: the load opens the index and succeeds.</summary>
    [Fact]
    public async Task ALoadThatMeetsTheSweep_OpensTheIndex_OnceTheSweepLetsGo()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IndexFile)!);
        var sweep = IndexLock.TakeAlone(IndexFile)!;
        var clock = new SteppingClock { OnTimer = n => { if (n == 10) sweep.Dispose(); } };

        var answer = await LoadAsync(clock);

        sweep.Dispose();
        answer["success"]!.Value<bool>().Should().BeTrue($"the load waited for the sweep: {answer}");
    }
}
