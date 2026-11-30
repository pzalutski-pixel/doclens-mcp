using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using FluentAssertions;

namespace DocLensMcp.Tests;

// Every document is parsed on a thread of its own with a large stack, whatever thread the call
// runs on, so an unforeseen recursion inside a parser needs far more input to overflow than a
// thread-pool stack would; and the call waits for the parse only as long as its own token allows.
// Pages that do overflow it are tested out of process (Mcp/NoPageEndsTheServerTests), because an
// overflow in process ends the test run.
public sealed class ParseStackTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>
    /// A Markdown format that, on the first document it reads, measures the
    /// stack it is given: how many frames of a kibibyte each it can nest before
    /// the runtime says the stack is nearly spent, up to <see cref="Enough"/>.
    /// </summary>
    private sealed class StackMeasuringMarkdown : IDocumentFormat
    {
        /// <summary>How far the measure goes: 128 MiB of frames, half the stack a parse is given.</summary>
        public const int Enough = 128 * 1024;

        public int? KibibytesReached { get; private set; }

        public string ContentType => "text/markdown";

        public StructuredDocument Parse(string text, CancellationToken cancellationToken)
        {
            KibibytesReached ??= Nest(0);
            return new MarkdownFormat().Parse(text, cancellationToken);
        }

        /// <summary>One more frame of a kibibyte while the stack has room and the measure is short of <see cref="Enough"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Nest(int depth)
        {
            Span<byte> frame = stackalloc byte[1024];
            frame[depth % frame.Length] = 1;
            if (depth >= Enough || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
                return depth;
            return Nest(depth + 1) + frame[depth % frame.Length] - 1;
        }
    }

    /// <summary>
    /// A load parses every document on a stack of at least 128 MiB; on a thread-pool thread's stack
    /// the measure stops near a mebibyte and a half.
    /// </summary>
    [Fact]
    public async Task EveryDocument_IsParsedOnAStackOfAtLeast128MiB_WhicheverThreadTheCallRunsOn()
    {
        var format = new StackMeasuringMarkdown();
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow,
            formats: new IDocumentFormat[] { format, new PlainTextFormat(), new HtmlFormat() });

        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        format.KibibytesReached.Should().Be(StackMeasuringMarkdown.Enough, "a parse is given a stack of its own, far larger than a thread pool thread's");
    }

    /// <summary>A Markdown format that, once armed, runs the call's clock out and then holds the parse until it is let go.</summary>
    private sealed class HoldingMarkdown : IDocumentFormat
    {
        private readonly TaskCompletionSource _letGo = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ManualTimeProvider? Armed { get; set; }

        public string ContentType => "text/markdown";

        public StructuredDocument Parse(string text, CancellationToken cancellationToken)
        {
            if (Armed is { } clock)
            {
                clock.Expire();
                // The hold is the test's, not the call's: the call's token is what must end the call's wait.
                _letGo.Task.Wait(TimeSpan.FromSeconds(20), CancellationToken.None);
            }
            return new MarkdownFormat().Parse(text, cancellationToken);
        }

        public void LetGo() => _letGo.TrySetResult();
    }

    /// <summary>
    /// The wait for a parse is the call's: a call whose time runs out while a parse is held ends at
    /// once, without waiting for the parse to finish.
    /// </summary>
    [Fact]
    public async Task ACallThatRunsOutWhileAParseIsHeld_Ends_WithoutWaitingForTheParse()
    {
        var format = new HoldingMarkdown();
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow,
            formats: new IDocumentFormat[] { format, new PlainTextFormat(), new HtmlFormat() });
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        _handbook.WriteSource("notes/held.md", "# Held\n\nText.\n");
        var clock = new ManualTimeProvider();
        format.Armed = clock;
        try
        {
            using var budget = new CallBudget(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(600), clock);
            var took = Stopwatch.StartNew();

            var map = () => tools.ToolSet.Operations.First(o => o.Definition.Name == "map").ExecuteAsync(new ToolArguments(new JsonObject(), "map"), budget);

            await map.Should().ThrowAsync<OperationCanceledException>();
            took.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "the call's token ends its wait for the parse");
        }
        finally
        {
            format.LetGo();
        }
    }
}
