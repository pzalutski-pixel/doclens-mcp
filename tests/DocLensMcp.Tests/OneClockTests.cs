using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// One clock. The answer clock, auto-load's bound and the index lock's wait all read the one
// TimeProvider the composition is given, so a test that runs that clock out runs out every one of
// them, and production has one place that says what time it is. Every wait is a timer of that
// clock, never a real-time WaitOne between readings of it.
public sealed class OneClockTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>
    /// A clock whose wall time is fixed, whose every timer has run out as it is
    /// made, and whose every reading of elapsed time is a minute past the last.
    /// </summary>
    private sealed class RunOutClock : TimeProvider
    {
        private readonly DateTimeOffset _at;
        private readonly ManualTimeProvider _timers = new(expired: true);
        private long _ticks;

        public RunOutClock(DateTimeOffset at)
        {
            _at = at;
        }

        public override DateTimeOffset GetUtcNow() => _at;

        public override long GetTimestamp() => Interlocked.Add(ref _ticks, TimestampFrequency * 60);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            _timers.CreateTimer(callback, state, dueTime, period);
    }

    private static readonly DateTimeOffset _later = TestCorpus.FixedNow.AddDays(3);

    /// <summary>Where the system's clock is chosen: the composition root, and nowhere else.</summary>
    private static readonly string[] _systemClockChoosers = { "Composition.cs" };

    /// <summary>
    /// Nothing under <c>src/</c> reads the system's clock but through the one
    /// <see cref="TimeProvider"/>: the wall clock is never read directly, the system's provider is
    /// named only where the composition root chooses it, and no wait or timer is made on anything
    /// else. A stopwatch that measures how long a sync took is a measurement for a report, not a time
    /// any code acts on, and is allowed.
    /// </summary>
    [Fact]
    public void NothingUnderSrc_ReadsAClockButTheTimeProvider()
    {
        var offenders = new List<string>();
        foreach (var file in SourceTree.Files)
        {
            foreach (var access in file.Nodes<Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax>())
            {
                var text = access.ToString();
                var clock = text is "DateTimeOffset.UtcNow" or "DateTimeOffset.Now" or "DateTime.UtcNow" or "DateTime.Now"
                    or "Stopwatch.GetTimestamp" or "Stopwatch.GetElapsedTime" or "System.Diagnostics.Stopwatch.GetTimestamp"
                    or "System.Diagnostics.Stopwatch.GetElapsedTime" or "Thread.Sleep" or "Environment.TickCount64"
                    || access.Name.Identifier.ValueText == "CancelAfter"
                    || (text == "TimeProvider.System" && !_systemClockChoosers.Contains(file.Relative));
                if (clock)
                    offenders.Add($"{file.Relative}: {text}");
            }
        }

        offenders.Should().BeEmpty("the answer clock, a call's and a load's bound and the index lock's wait all read one TimeProvider");
        _systemClockChoosers.Where(chooser => !SourceTree.Named(chooser).Text.Contains("TimeProvider.System", StringComparison.Ordinal))
            .Should().BeEmpty("a file allowed to choose the system's clock really does, so the allow-list names no file that has stopped");
    }

    /// <summary>
    /// Every wait in a file that a real timer ends, read by the member each call, creation and
    /// assignment binds to: of the platform's own types, a handle's <c>WaitOne</c>, <c>WaitAll</c>,
    /// <c>WaitAny</c> or <c>SignalAndWait</c>, a spin, a thread's sleep; a
    /// <c>Wait</c>, <c>WaitForExit</c> or thread's <c>Join</c> given a time; a
    /// <c>WaitAsync</c> or a <c>Task.Delay</c> given a time and not the one
    /// clock; any other member given a timeout and not the clock — a monitor's
    /// <c>TryEnter</c>, a reader-writer lock's <c>TryEnter…Lock</c>, a blocking
    /// collection's <c>TryTake</c>, a watcher's <c>WaitForChanged</c>; a timer,
    /// or a cancellation source or periodic timer made with a time and without
    /// the clock; and any timeout property — an HTTP client's <c>Timeout</c>, a
    /// handler's <c>ConnectTimeout</c> — set to anything but infinite. A method
    /// of doclens's own is no wait, whatever it is called. SQLite's busy
    /// timeout is the one wait the clock does not own, and the one property the
    /// rule lets through.
    /// </summary>
    private static List<string> RealTimeWaits(CSharpCompilation compilation, SourceFile file)
    {
        var model = compilation.GetSemanticModel(file.Root.SyntaxTree);
        var found = new List<string>();
        foreach (var call in file.Nodes<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || !OfThePlatform(method.ContainingType))
                continue;
            var (timed, clocked, type) = (Timed(method), method.Parameters.Any(p => p.Type.Name == "TimeProvider"), method.ContainingType);
            if ((method.Name is "WaitOne" or "WaitAll" or "WaitAny" or "SignalAndWait" && Is(type, "System.Threading.WaitHandle"))
                || (method.Name == "SpinUntil" && Is(type, "System.Threading.SpinWait"))
                || (method.Name is "Sleep" or "SpinWait" && Is(type, "System.Threading.Thread"))
                || (method.Name == "Join" && Is(type, "System.Threading.Thread") && timed)
                || (method.Name is "Wait" or "WaitForExit" && timed)
                || ((method.Name == "WaitAsync" || (method.Name == "Delay" && Is(type, "System.Threading.Tasks.Task"))) && timed && !clocked)
                || (TakesATimeout(method) && !clocked))
                found.Add(call.ToString());
        }
        foreach (var creation in file.Nodes<BaseObjectCreationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(creation).Symbol is not IMethodSymbol constructor)
                continue;
            var type = constructor.ContainingType.Name;
            if (type is "SpinWait" or "Timer"
                || (type is "CancellationTokenSource" or "PeriodicTimer" && Timed(constructor)
                    && constructor.Parameters.All(p => p.Type.Name != "TimeProvider")))
                found.Add(creation.ToString());
        }
        foreach (var assignment in file.Nodes<AssignmentExpressionSyntax>())
        {
            if (model.GetSymbolInfo(assignment.Left).Symbol is IPropertySymbol { Name: var name } property
                && name.EndsWith("Timeout", StringComparison.Ordinal)
                && !(name == "DefaultTimeout" && property.ContainingType.Name == "SqliteConnectionStringBuilder")
                && assignment.Right.ToString() is not ("Timeout.InfiniteTimeSpan" or "System.Threading.Timeout.InfiniteTimeSpan"))
                found.Add(assignment.ToString());
        }
        return found;
    }

    /// <summary>Whether a member takes a time: milliseconds as an int, or a TimeSpan.</summary>
    private static bool Timed(IMethodSymbol method) =>
        method.Parameters.Any(p => p.Type.SpecialType == SpecialType.System_Int32 || p.Type.Name == "TimeSpan");

    /// <summary>Whether a member takes a timeout, as the platform names one: milliseconds or a span, called a timeout.</summary>
    private static bool TakesATimeout(IMethodSymbol method) =>
        method.Parameters.Any(p => p.Name is "millisecondsTimeout" or "timeout"
                                   && (p.Type.SpecialType == SpecialType.System_Int32 || p.Type.Name == "TimeSpan"));

    /// <summary>Whether a type is the platform's own: declared in <c>System</c> or a namespace under it.</summary>
    private static bool OfThePlatform(INamedTypeSymbol type)
    {
        var name = type.ContainingNamespace.ToDisplayString();
        return name == "System" || name.StartsWith("System.", StringComparison.Ordinal);
    }

    /// <summary>Whether a type is the named one or derives from it.</summary>
    private static bool Is(INamedTypeSymbol? type, string name)
    {
        for (; type != null; type = type.BaseType)
        {
            if (type.ToDisplayString() == name)
                return true;
        }
        return false;
    }

    /// <summary>Planted source, compiled with <c>src</c> as a file of its own, so the rule reads it as it reads the tree.</summary>
    private static List<string> RealTimeWaitsIn(string source)
    {
        var (compilation, file) = SourceSemantics.SrcWith("Planted.cs", source);
        SourceSemantics.Errors(compilation, file).Should().BeEmpty("the plant is code that builds");
        return RealTimeWaits(compilation, file);
    }

    /// <summary>
    /// Nothing under <c>src/</c> waits on a real timer, so a test that runs the one clock out runs
    /// every wait out: the index lock's wait does not sleep on a handle between readings of the
    /// clock, and nothing is bounded by HttpClient's own timer. The scan is proved against planted
    /// source holding each shape.
    /// </summary>
    [Fact]
    public void NothingUnderSrc_WaitsOnARealTimer()
    {
        var offenders = SourceTree.Files.SelectMany(f => RealTimeWaits(SourceSemantics.Src, f).Select(w => $"{f.Relative}: {w}")).ToList();

        offenders.Should().BeEmpty("every wait and every request's bound runs on the one TimeProvider");
        var planted = RealTimeWaitsIn("""
            namespace DocLensMcp;
            internal static class X
            {
                public static async Task M(CancellationToken t, WaitHandle h, Task task, TimeProvider time)
                {
                    h.WaitOne(5);
                    WaitHandle.WaitAll(new[] { h }, 5);
                    Thread.Sleep(5);
                    SpinWait.SpinUntil(() => false, 5);
                    task.Wait(5);
                    await Task.Delay(5, t);
                    await Task.Delay(TimeSpan.FromSeconds(1));
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    using var timer = new Timer(_ => { }, null, 5, 5);
                    var http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
                    http.Timeout = TimeSpan.FromSeconds(30);
                    await Task.Delay(TimeSpan.FromSeconds(1), time, t);
                    using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(1), time);
                    var unbounded = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                    task.Wait();
                }
            }
            """);
        planted.Should().HaveCount(11, "each real-time wait planted above is found, and none of the clock's own");
    }

    /// <summary>
    /// A wait is what its symbol is, a member of a platform type that takes a time, not what it is
    /// called: a monitor, a reader-writer lock, a blocking collection and a file-system watcher, each
    /// given five seconds, are found, and a doclens method called <c>Sleep</c> is not.
    /// </summary>
    [Fact]
    public void TheClockRule_ReadsAWaitByItsSymbol_NotByItsName()
    {
        var planted = RealTimeWaitsIn("""
            using System.Collections.Concurrent;
            namespace DocLensMcp;
            internal static class X
            {
                public static void M(object gate, ReaderWriterLockSlim rw, BlockingCollection<int> queue, FileSystemWatcher watcher)
                {
                    Monitor.TryEnter(gate, TimeSpan.FromSeconds(5));
                    rw.TryEnterWriteLock(5000);
                    queue.TryTake(out _, 5000);
                    watcher.WaitForChanged(WatcherChangeTypes.All, 5000);
                }
            }
            """);
        planted.Should().HaveCount(4, "each is a wait a real timer ends");

        var honest = RealTimeWaitsIn("""
            namespace DocLensMcp;
            internal static class Cat
            {
                public static int Sleep(string who) => who.Length;

                public static int Nap() => Sleep("cat");
            }
            """);
        honest.Should().BeEmpty("a doclens method called Sleep waits on nothing");
    }

    [Fact]
    public async Task TheAnswerClock_IsTheTimeProvider()
    {
        using var tools = new TestTools(_handbook.Config, time: new RunOutClock(_later));

        var meta = TestCorpus.Meta(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        meta["verifiedAt"]!.Value<string>().Should().Be("2026-09-21T12:00:00.000Z");
    }

    /// <summary>
    /// Auto-load's bound runs out when the one clock says so. It is no real
    /// timer: on a clock whose timers have all run out, it does not wait the
    /// configured seconds on a connector that never answers.
    /// </summary>
    [Fact]
    public async Task AutoLoadsBound_RunsOnTheTimeProvider()
    {
        var config = _handbook.Config with { CorpusPath = _handbook.Root };
        var connector = new FakeConnector(_handbook.Root) { BlockOnList = true };
        using var tools = new TestTools(config, connectorFactory: _ => connector, time: new RunOutClock(_later));

        var problem = await tools.ToolSet.AutoLoadAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        problem.Should().Be("timed out after 600s (DOCLENS_LOAD_TIMEOUT_SECONDS)");
        connector.Lists.Should().Be(1, "the listing was reached and then cancelled");
    }

    /// <summary>
    /// A task's <c>WaitAsync</c> given a time and no clock, a process's <c>WaitForExit</c> and a
    /// thread's <c>Join</c> given a time, a thread's spin and a handler's own timeout are real-time
    /// waits; a <c>Task.Delay</c> or a <c>WaitAsync</c> given the one clock, and a <c>WaitAsync</c>
    /// given only a token, are not. The rule reads each by the member it binds to, so a spelling
    /// cannot hide one.
    /// </summary>
    [Fact]
    public void EveryRealTimeWait_IsFound_AndTheClocksOwnAreNot()
    {
        const string Source = """
            using System.Diagnostics;
            using System.Net.Http;
            namespace DocLensMcp;
            internal static class Planted
            {
                public static async Task M(Task work, Process process, Thread thread, TimeProvider time, CancellationToken token)
                {
                    await work.WaitAsync(TimeSpan.FromSeconds(1));
                    await work.WaitAsync(TimeSpan.FromSeconds(1), token);
                    process.WaitForExit(1000);
                    process.WaitForExit(TimeSpan.FromSeconds(1));
                    thread.Join(1000);
                    Thread.SpinWait(10);
                    using var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) };
                    handler.Expect100ContinueTimeout = TimeSpan.FromSeconds(1);
                    await Task.Delay(TimeSpan.FromSeconds(1), time);
                    await Task.Delay(TimeSpan.FromSeconds(1), time, token);
                    await work.WaitAsync(TimeSpan.FromSeconds(1), time);
                    await work.WaitAsync(token);
                    handler.ConnectTimeout = Timeout.InfiniteTimeSpan;
                }
            }
            """;
        RealTimeWaitsIn(Source).Should().Equal(
            "work.WaitAsync(TimeSpan.FromSeconds(1))", "work.WaitAsync(TimeSpan.FromSeconds(1), token)", "process.WaitForExit(1000)",
            "process.WaitForExit(TimeSpan.FromSeconds(1))", "thread.Join(1000)", "Thread.SpinWait(10)",
            "ConnectTimeout = TimeSpan.FromSeconds(5)", "handler.Expect100ContinueTimeout = TimeSpan.FromSeconds(1)");
    }
}
