using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static DocLensMcp.Tests.BoundedWaitRule;

namespace DocLensMcp.Tests;

// No wait in src or the tests goes without a bound: a wait on a child process, a task or a
// handle that nothing bounds holds a whole test run, with the test host idle, when what it waits
// on never finishes. BoundedWaitRule reads every call and member access by the type it binds to,
// so a wait is found however it is spelled and a property of the same name on another type is
// not one. It knows a thread joined, a semaphore awaited, an infinite bound, a token that is
// none, a spin, a process read to its end and a task blocked on through its awaiter. It guards
// against an honest mistake, not deliberate evasion.
public sealed class BoundedWaitTests
{
    [Fact]
    public void NothingInSrcOrTheTests_WaitsWithoutABound()
    {
        var waits = SourceTree.Files.AsParallel().SelectMany(f => UnboundedWaits(SourceSemantics.Src, f).ToList())
            .Concat(SourceSemantics.TestFiles.AsParallel().SelectMany(f => UnboundedWaits(SourceSemantics.Tests, f).ToList()))
            .Order(StringComparer.Ordinal).ToList();

        waits.Should().BeEmpty("every wait has a bound:\n" + string.Join("\n", waits));
    }

    /// <summary>The compilation the rule reads for the tests binds as their build does: the rule is only as good as the binding.</summary>
    [Fact]
    public void TheTestsTheRuleReads_CompileAsTheBuildDoes()
    {
        SourceSemantics.Tests.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()).Take(10)
            .Should().BeEmpty();
    }

    /// <summary>Each unbounded wait the rule speaks of is found, and the same waits given a bound — and a Result that is no task's — are not.</summary>
    [Fact]
    public void EveryUnboundedWait_IsFound_AndABoundedOneIsNot()
    {
        const string Source = """
            using System.Diagnostics;
            namespace DocLensMcp.Tests;
            internal sealed record Outcome(int Result);
            internal static class Planted
            {
                public static async Task M(Process process, Task<int> answer, Task work, ManualResetEventSlim signal, CancellationToken token)
                {
                    process.WaitForExit();
                    process.WaitForExit(1000);
                    process.WaitForExit(TimeSpan.FromSeconds(1));
                    await process.WaitForExitAsync();
                    await process.WaitForExitAsync(token);
                    work.Wait();
                    work.Wait(token);
                    work.Wait(1000);
                    Task.WaitAll(work, answer);
                    Task.WaitAll(new[] { work }, TimeSpan.FromSeconds(1));
                    signal.Wait();
                    signal.Wait(TimeSpan.FromSeconds(1));
                    _ = answer.Result;
                    _ = new Outcome(1).Result;
                }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = SourceSemantics.Tests.AddSyntaxTrees(tree);
        var planted = new SourceFile("Planted.cs", "Planted.cs", Source, (CompilationUnitSyntax)tree.GetRoot());
        SourceSemantics.Errors(compilation, planted).Should().BeEmpty("the plant is code that builds");

        UnboundedWaits(compilation, planted).Select(w => w[(w.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().Equal(
            "process.WaitForExit()", "await process.WaitForExitAsync()", "work.Wait()", "work.Wait(token)", "Task.WaitAll(work, answer)",
            "signal.Wait()", "answer.Result");

        // A thread joined, a semaphore awaited, a bound that is infinite, a token that is none, a spin with no timeout, a
        // process's output read to its end, and a task blocked on through its awaiter are found; the same waits bounded, a
        // reader that is no process's stream, and a finite delay blocked on are not.
        const string More = """
            using System.Diagnostics;
            namespace DocLensMcp.Tests;
            internal static class PlantedMore
            {
                public static async Task M(Process process, Thread thread, Task work, SemaphoreSlim gate, CancellationToken token)
                {
                    thread.Join();
                    thread.Join(1000);
                    await gate.WaitAsync();
                    await gate.WaitAsync(token);
                    await gate.WaitAsync(TimeSpan.FromSeconds(1));
                    await process.WaitForExitAsync(CancellationToken.None);
                    await process.WaitForExitAsync(default);
                    work.Wait(Timeout.Infinite);
                    work.Wait(Timeout.InfiniteTimeSpan);
                    process.WaitForExit(-1);
                    await work.WaitAsync(Timeout.InfiniteTimeSpan);
                    SpinWait.SpinUntil(() => false);
                    SpinWait.SpinUntil(() => false, 1000);
                    _ = process.StandardOutput.ReadToEnd();
                    _ = process.StandardError.ReadLine();
                    _ = await process.StandardOutput.ReadToEndAsync(token);
                    work.GetAwaiter().GetResult();
                    Task.Delay(TimeSpan.FromSeconds(1), token).GetAwaiter().GetResult();
                    using var reader = new StringReader("x");
                    _ = reader.ReadToEnd();
                    _ = string.Join(",", "a", "b");
                }
            }
            """;
        var moreTree = CSharpSyntaxTree.ParseText(More, new CSharpParseOptions(LanguageVersion.Preview));
        var withMore = SourceSemantics.Tests.AddSyntaxTrees(moreTree);
        var more = new SourceFile("PlantedMore.cs", "PlantedMore.cs", More, (CompilationUnitSyntax)moreTree.GetRoot());
        SourceSemantics.Errors(withMore, more).Should().BeEmpty("the plant is code that builds");

        UnboundedWaits(withMore, more).Select(w => w[(w.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().Equal(
            "thread.Join()", "await gate.WaitAsync()", "await process.WaitForExitAsync(CancellationToken.None)",
            "await process.WaitForExitAsync(default)", "work.Wait(Timeout.Infinite)", "work.Wait(Timeout.InfiniteTimeSpan)",
            "process.WaitForExit(-1)", "await work.WaitAsync(Timeout.InfiniteTimeSpan)", "SpinWait.SpinUntil(() => false)",
            "process.StandardOutput.ReadToEnd()", "process.StandardError.ReadLine()", "work.GetAwaiter().GetResult()");
    }

    /// <summary>
    /// Found: a process's stream read to its end and awaited with no token, directly or through
    /// a local; a process's stream held in a local and read to its end; and a task's awaiter held
    /// in a local and blocked on. The same reads given a token or a bound, and the one clock's
    /// delay blocked on through a local, are not refused. A wait is a wait by its type: a method
    /// of the source's own called <c>Wait</c>, <c>WaitForExit</c> or <c>WaitAsync</c> is no
    /// wait, while a handle of a type that derives from the platform's still is.
    /// </summary>
    [Fact]
    public void AWaitThroughALocalOrAnAwait_IsFound_AndAMethodOfTheSourcesOwn_IsNoWait()
    {
        const string Source = """
            using System.Diagnostics;
            namespace DocLensMcp.Tests;
            internal sealed class Gate
            {
                public void Wait() { }
                public void WaitForExit() { }
                public Task WaitAsync() => Task.CompletedTask;
            }
            internal sealed class Signal : EventWaitHandle
            {
                public Signal() : base(false, EventResetMode.AutoReset) { }
            }
            internal static class PlantedLocals
            {
                public static async Task M(Process p, Process process, Task work, CancellationToken token, TimeProvider time)
                {
                    var stderrTask = p.StandardError.ReadToEndAsync();
                    await stderrTask;
                    _ = await process.StandardOutput.ReadToEndAsync();
                    _ = await process.StandardOutput.ReadLineAsync();
                    var output = process.StandardOutput;
                    output.ReadToEnd();
                    var awaiter = work.GetAwaiter();
                    awaiter.GetResult();
                    new Signal().WaitOne();
                    _ = await process.StandardOutput.ReadToEndAsync(token);
                    var bounded = process.StandardError.ReadToEndAsync();
                    _ = await bounded.WaitAsync(TimeSpan.FromSeconds(1), time, token);
                    Task.Delay(TimeSpan.FromSeconds(1), time, token).GetAwaiter().GetResult();
                    var delay = Task.Delay(TimeSpan.FromSeconds(1), time, token).GetAwaiter();
                    delay.GetResult();
                    new Gate().Wait();
                    new Gate().WaitForExit();
                    await new Gate().WaitAsync();
                    new Signal().WaitOne(1000);
                }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = SourceSemantics.Tests.AddSyntaxTrees(tree);
        var planted = new SourceFile("PlantedLocals.cs", "PlantedLocals.cs", Source, (CompilationUnitSyntax)tree.GetRoot());
        SourceSemantics.Errors(compilation, planted).Should().BeEmpty("the plant is code that builds");

        UnboundedWaits(compilation, planted).Select(w => w[(w.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().BeEquivalentTo(
            "await stderrTask", "await process.StandardOutput.ReadToEndAsync()", "await process.StandardOutput.ReadLineAsync()",
            "output.ReadToEnd()", "awaiter.GetResult()", "new Signal().WaitOne()");
    }

    /// <summary>
    /// A wait resolved step by step: a read made with
    /// <c>ConfigureAwait</c>, held in a local and awaited; reads awaited
    /// through <c>Task.WhenAll</c> or <c>Task.WhenAny</c>, each argument read
    /// as awaited, the result kept or not, an argument written in the call, in
    /// an array or held in a local. The same reads given a token, and the one
    /// clock's delay blocked on through a local or through
    /// <c>ConfigureAwait</c>, are not refused.
    /// </summary>
    [Fact]
    public void AWaitResolvedStepByStep_IsFound_AndADelayReachedThatWayIsNot()
    {
        const string Source = """
            using System.Diagnostics;
            namespace DocLensMcp.Tests;
            internal static class PlantedResolved
            {
                public static async Task M(Process p, CancellationToken token, TimeProvider time)
                {
                    var pending = p.StandardError.ReadToEndAsync().ConfigureAwait(false);
                    await pending;
                    await Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
                    var both = await Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
                    await Task.WhenAny(p.StandardOutput.ReadLineAsync(), p.StandardError.ReadLineAsync());
                    var output = p.StandardOutput.ReadToEndAsync();
                    await Task.WhenAll(new[] { output });
                    var all = Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync()).ConfigureAwait(false);
                    await all;
                    await Task.WhenAll(p.StandardOutput.ReadToEndAsync(token), p.StandardError.ReadToEndAsync(token));
                    var d = Task.Delay(TimeSpan.FromSeconds(1), time, token);
                    d.GetAwaiter().GetResult();
                    Task.Delay(TimeSpan.FromSeconds(1), time, token).ConfigureAwait(false).GetAwaiter().GetResult();
                    var configured = Task.Delay(TimeSpan.FromSeconds(1), time, token).ConfigureAwait(false);
                    configured.GetAwaiter().GetResult();
                }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = SourceSemantics.Tests.AddSyntaxTrees(tree);
        var planted = new SourceFile("PlantedResolved.cs", "PlantedResolved.cs", Source, (CompilationUnitSyntax)tree.GetRoot());
        SourceSemantics.Errors(compilation, planted).Should().BeEmpty("the plant is code that builds");

        UnboundedWaits(compilation, planted).Select(w => w[(w.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().Equal(
            "await pending", "await Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync())",
            "await Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync())",
            "await Task.WhenAny(p.StandardOutput.ReadLineAsync(), p.StandardError.ReadLineAsync())", "await Task.WhenAll(new[] { output })",
            "await all");
    }

    /// <summary>
    /// A <c>WhenAny</c> is unbounded only when every task it is given is, so a
    /// delay given a finite time among them bounds it, while one of unbounded
    /// reads alone is refused. Tasks in an array or a collection initializer
    /// are read as awaited, a bound or a token held in a local is read as its
    /// initializer, and a line with two waits is named once.
    /// </summary>
    [Fact]
    public void AWhenAnyGivenADelay_IsBounded_AndInitializersAndLocalsAreFollowed()
    {
        const string Source = """
            using System.Diagnostics;
            namespace DocLensMcp.Tests;
            internal static class PlantedFollowed
            {
                public static async Task M(Process p, Task work, SemaphoreSlim gate, CancellationToken token, TimeProvider time)
                {
                    await Task.WhenAny(p.StandardOutput.ReadToEndAsync(), Task.Delay(TimeSpan.FromSeconds(5), time, token));
                    var t = p.StandardOutput.ReadToEndAsync();
                    if (await Task.WhenAny(t, Task.Delay(5000, token)) != t)
                        p.Kill();
                    await Task.WhenAny(p.StandardOutput.ReadLineAsync(), p.StandardError.ReadLineAsync());
                    Task[] u1 = { p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync() };
                    await Task.WhenAll(u1);
                    var u4 = new List<Task<string>> { p.StandardOutput.ReadToEndAsync() };
                    await Task.WhenAll(u4);
                    var u12 = Timeout.InfiniteTimeSpan;
                    Task.Delay(u12).GetAwaiter().GetResult();
                    var u8 = Timeout.InfiniteTimeSpan;
                    work.Wait(u8);
                    var u21 = -1;
                    p.WaitForExit(u21);
                    var u9 = CancellationToken.None;
                    await gate.WaitAsync(u9);
                    work.Wait(); work.Wait();
                    var finite = TimeSpan.FromSeconds(1);
                    work.Wait(finite);
                    var real = token;
                    await gate.WaitAsync(real);
                }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = SourceSemantics.Tests.AddSyntaxTrees(tree);
        var planted = new SourceFile("PlantedFollowed.cs", "PlantedFollowed.cs", Source, (CompilationUnitSyntax)tree.GetRoot());
        SourceSemantics.Errors(compilation, planted).Should().BeEmpty("the plant is code that builds");

        UnboundedWaits(compilation, planted).Select(w => w[(w.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().Equal(
            "Task.Delay(u12).GetAwaiter().GetResult()", "work.Wait(u8)", "p.WaitForExit(u21)", "await gate.WaitAsync(u9)", "work.Wait()",
            "await Task.WhenAny(p.StandardOutput.ReadLineAsync(), p.StandardError.ReadLineAsync())", "await Task.WhenAll(u1)",
            "await Task.WhenAll(u4)");
    }

    /// <summary>
    /// A read raced against a finite delay through a
    /// <c>WhenAny</c> the rule finds bounded, and taken once the race is won,
    /// is bounded — awaited (<c>await read</c> after the race) or blocked on
    /// through its awaiter. A read raced only against another read, or never
    /// raced, is still refused.
    /// </summary>
    [Fact]
    public void AReadRacedAgainstADelay_IsBounded_WhenItIsTakenAfterTheRace()
    {
        const string Source = """
            using System.Diagnostics;
            namespace DocLensMcp.Tests;
            internal static class PlantedRaced
            {
                public static async Task M(Process p, CancellationToken token, TimeProvider time)
                {
                    var read = p.StandardOutput.ReadToEndAsync();
                    if (await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5), time, token)) != read)
                    {
                        p.Kill(true);
                        return;
                    }
                    var text = await read;
                    var error = p.StandardError.ReadToEndAsync();
                    Task[] race = { error, Task.Delay(TimeSpan.FromSeconds(5), time, token) };
                    await Task.WhenAny(race);
                    var more = error.GetAwaiter().GetResult();
                    var line = p.StandardOutput.ReadLineAsync();
                    var other = p.StandardError.ReadLineAsync();
                    await Task.WhenAny(line, other);
                    var first = await line;
                    var never = p.StandardOutput.ReadToEndAsync();
                    var last = await never.ConfigureAwait(false);
                }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = SourceSemantics.Tests.AddSyntaxTrees(tree);
        var planted = new SourceFile("PlantedRaced.cs", "PlantedRaced.cs", Source, (CompilationUnitSyntax)tree.GetRoot());
        SourceSemantics.Errors(compilation, planted).Should().BeEmpty("the plant is code that builds");

        UnboundedWaits(compilation, planted).Select(w => w[(w.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().Equal(
            "await Task.WhenAny(line, other)", "await line", "await never.ConfigureAwait(false)");
    }
}
