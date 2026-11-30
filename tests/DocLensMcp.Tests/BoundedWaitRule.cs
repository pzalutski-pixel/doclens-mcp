using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace DocLensMcp.Tests;

/// <summary>
/// Finds every wait in a file that nothing bounds, since such a wait holds a whole test run when
/// what it waits on never finishes. Each wait is found by the member it binds to, so it is found
/// however it is spelled and a member of the same name on another type is not one. It guards
/// against an honest mistake, not deliberate evasion.
/// </summary>
internal static class BoundedWaitRule
{
    /// <summary>The waits that take a bound: each is unbounded when it is given none.</summary>
    private static readonly HashSet<string> _waits = new(StringComparer.Ordinal) { "Wait", "WaitOne", "WaitAll", "WaitAny", "WaitForExit" };

    /// <summary>
    /// Every wait in a file that nothing bounds, each read by the member it binds to: a
    /// <c>Wait</c>, <c>WaitOne</c>, <c>WaitAll</c>, <c>WaitAny</c>, <c>WaitForExit</c>, a thread's
    /// <c>Join</c> or <c>SpinWait.SpinUntil</c> given no time or an infinite one
    /// (<c>Timeout.Infinite</c>, <c>Timeout.InfiniteTimeSpan</c>, <c>-1</c>); a
    /// <c>WaitAsync</c> or <c>WaitForExitAsync</c> given neither a finite time
    /// nor a token, <c>CancellationToken.None</c> and <c>default</c> being none;
    /// a synchronous <c>ReadToEnd</c> or <c>ReadLine</c> on a process's output
    /// or error, or one awaited with no token, alone or through a
    /// <c>Task.WhenAll</c> or <c>Task.WhenAny</c> as <see cref="AwaitsUnbounded"/>
    /// reads them; a task blocked on through <c>GetAwaiter().GetResult()</c>
    /// unless it is the platform's delay or <c>WaitAsync</c> given a finite
    /// time; and the <c>Result</c> of a task. A local <see cref="Raced"/>
    /// against a finite delay is taken, awaited or blocked on, within a bound.
    /// Every value, a bound and a token included, is read as
    /// <see cref="Resolved"/> resolves it, and each line is named once.
    /// </summary>
    internal static IEnumerable<string> UnboundedWaits(CSharpCompilation compilation, SourceFile file) =>
        EveryUnboundedWait(compilation, file).Distinct(StringComparer.Ordinal);

    private static IEnumerable<string> EveryUnboundedWait(CSharpCompilation compilation, SourceFile file)
    {
        var model = compilation.GetSemanticModel(file.Root.SyntaxTree);
        foreach (var call in file.Nodes<InvocationExpressionSyntax>())
        {
            if (model.GetOperation(call) is IInvocationOperation bound && Unbounded(model, bound))
                yield return $"{file.Relative}:{file.LineOf(call)}: {Written(call)}";
        }
        foreach (var awaited in file.Nodes<AwaitExpressionSyntax>())
        {
            if (model.GetOperation(awaited) is IAwaitOperation wait && AwaitsUnbounded(model, wait.Operation, 0) && !Raced(model, wait.Operation))
                yield return $"{file.Relative}:{file.LineOf(awaited)}: {awaited}";
        }
        foreach (var access in file.Nodes<MemberAccessExpressionSyntax>().Where(a => a.Name.Identifier.ValueText == "Result"))
        {
            if (model.GetSymbolInfo(access).Symbol is IPropertySymbol { ContainingType.Name: "Task" or "ValueTask" } property
                && property.ContainingType.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks")
                yield return $"{file.Relative}:{file.LineOf(access)}: {access}";
        }
    }

    /// <summary>Whether a call waits with nothing to end the wait.</summary>
    private static bool Unbounded(SemanticModel model, IInvocationOperation call)
    {
        var method = call.TargetMethod;
        var type = method.ContainingType?.ToDisplayString();
        switch (method.Name)
        {
            case "Join" when type == "System.Threading.Thread":
            case "SpinUntil" when type == "System.Threading.SpinWait":
            case var name when _waits.Contains(name) && Platforms(method):
                return !call.Arguments.Any(a => FiniteTime(model, a));
            case "WaitAsync" or "WaitForExitAsync" when Platforms(method):
                return !call.Arguments.Any(a => FiniteTime(model, a) || AToken(model, a));
            case "ReadToEnd" or "ReadLine":
                return ProcessStream(model, call.Instance);
            case "GetResult" when Resolved(model, call.Instance) is IInvocationOperation { TargetMethod.Name: "GetAwaiter" } awaiter:
                return !(Resolved(model, awaiter.Instance) is IInvocationOperation { TargetMethod.Name: "Delay" or "WaitAsync" } blocked
                         && Platforms(blocked.TargetMethod) && blocked.Arguments.Any(a => FiniteTime(model, a)))
                       && !Raced(model, awaiter.Instance);
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether a method is the platform's own — declared, or overriding one
    /// declared, on a type in <c>System</c> or a namespace under it, such as
    /// Task, Process, SemaphoreSlim or WaitHandle. A method of the source's own is no wait,
    /// whatever it is called.
    /// </summary>
    private static bool Platforms(IMethodSymbol method)
    {
        for (var m = method.OriginalDefinition; m != null; m = m.OverriddenMethod)
        {
            var space = m.ContainingType?.ContainingNamespace.ToDisplayString();
            if (space == "System" || space?.StartsWith("System.", StringComparison.Ordinal) == true)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Whether an awaited call reads a process's stream to its end or to its
    /// next line with no token to end the read: it waits as long as the
    /// process holds the pipe.
    /// </summary>
    private static bool UnboundedStreamRead(SemanticModel model, IInvocationOperation read) =>
        read.TargetMethod.Name is "ReadToEndAsync" or "ReadLineAsync" && ProcessStream(model, read.Instance) && !read.Arguments.Any(a => AToken(model, a));

    /// <summary>Whether a value is a process's standard output or error, directly or through a local's initializer.</summary>
    private static bool ProcessStream(SemanticModel model, IOperation? value) =>
        Resolved(model, value) is IPropertyReferenceOperation { Property.Name: "StandardOutput" or "StandardError" } stream
        && stream.Property.ContainingType.ToDisplayString() == "System.Diagnostics.Process";

    /// <summary>
    /// Whether awaiting a task waits on nothing that ends, the task resolved:
    /// a process's stream read with no token; a <c>Task.WhenAll</c> given one
    /// such task; or a <c>Task.WhenAny</c> given only such tasks, since any
    /// other one — a delay given a finite time among them — ends it. The tasks either is given
    /// are read wherever they are written: in the call, in an array or a collection, with
    /// <c>new</c>, as a collection expression or as an initializer alone, or held in a local.
    /// </summary>
    private static bool AwaitsUnbounded(SemanticModel model, IOperation value, int depth)
    {
        var task = Resolved(model, value);
        if (depth < 8 && task is IInvocationOperation { TargetMethod.Name: "WhenAll" or "WhenAny" } join
            && join.TargetMethod.ContainingType.ToDisplayString() == "System.Threading.Tasks.Task")
        {
            var tasks = join.Arguments.SelectMany(a => Elements(Resolved(model, a.Value))).ToList();
            return join.TargetMethod.Name == "WhenAll"
                ? tasks.Any(t => AwaitsUnbounded(model, t, depth + 1))
                : tasks.Count > 0 && tasks.All(t => AwaitsUnbounded(model, t, depth + 1));
        }
        return task is IInvocationOperation read && UnboundedStreamRead(model, read);
    }

    /// <summary>
    /// Whether a task is a local that a <c>Task.WhenAny</c> the rule finds
    /// bounded is given in the member that declares it: the
    /// read raced against a delay given a finite time and taken once the race
    /// is won. The local is read with conversions and <c>ConfigureAwait</c>
    /// taken off, and the tasks the <c>WhenAny</c> is given wherever
    /// <see cref="AwaitsUnbounded"/> reads them.
    /// </summary>
    private static bool Raced(SemanticModel model, IOperation? task)
    {
        var taken = task == null ? null : Unconverted(task);
        if (taken is IInvocationOperation { TargetMethod.Name: "ConfigureAwait", Instance: { } configured } configure && Platforms(configure.TargetMethod))
            return Raced(model, configured);
        if (taken is not ILocalReferenceOperation { Local: var local }
            || local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax().FirstAncestorOrSelf<MemberDeclarationSyntax>() is not { } member)
            return false;
        return member.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
            model.GetOperation(call) is IInvocationOperation { TargetMethod.Name: "WhenAny" } race
            && race.TargetMethod.ContainingType.ToDisplayString() == "System.Threading.Tasks.Task"
            && !AwaitsUnbounded(model, race, 0)
            && race.Arguments.SelectMany(a => Elements(Resolved(model, a.Value)).Prepend(a.Value))
                .Any(given => Unconverted(given) is ILocalReferenceOperation raced && SymbolEqualityComparer.Default.Equals(raced.Local, local)));
    }

    private static IOperation Unconverted(IOperation value) => value is IConversionOperation conversion ? Unconverted(conversion.Operand) : value;

    /// <summary>The elements of an array or a collection — with <c>new</c>, as a collection expression or as an initializer alone — or the value itself.</summary>
    private static IEnumerable<IOperation> Elements(IOperation? value) => value switch
    {
        null => Enumerable.Empty<IOperation>(),
        IArrayCreationOperation { Initializer: { } initializer } => initializer.ElementValues,
        IArrayInitializerOperation initializer => initializer.ElementValues,
        ICollectionExpressionOperation collection => collection.Elements,
        IObjectCreationOperation { Initializer: IObjectOrCollectionInitializerOperation collection } =>
            collection.Initializers.OfType<IInvocationOperation>().SelectMany(add => add.Arguments.Select(a => a.Value)),
        _ => new[] { value }
    };

    /// <summary>
    /// What a value holds, taken a step at a time until nothing changes: the
    /// compiler's conversions and the platform's <c>ConfigureAwait</c> taken
    /// off, and a local read as its initializer, in any order and as often as
    /// they come.
    /// </summary>
    private static IOperation? Resolved(SemanticModel model, IOperation? value)
    {
        for (var step = 0; value != null && step < 16; step++)
        {
            var held = value switch
            {
                IConversionOperation conversion => conversion.Operand,
                IInvocationOperation { TargetMethod.Name: "ConfigureAwait", Instance: { } task } configure when Platforms(configure.TargetMethod) => task,
                ILocalReferenceOperation local when SourceSemantics.Initializer(local.Local) is { } initializer => model.GetOperation(initializer),
                _ => null
            };
            if (held == null)
                return value;
            value = held;
        }
        return value;
    }

    /// <summary>
    /// A time handed to a wait that ends: milliseconds or a span, and not the
    /// infinite one by any of its names, the value resolved so a local holding
    /// it is read as what it holds.
    /// </summary>
    private static bool FiniteTime(SemanticModel model, IArgumentOperation argument)
    {
        if (argument.Parameter?.Type is not { } type || (type.SpecialType != SpecialType.System_Int32 && type.Name != "TimeSpan"))
            return false;
        if (argument.ArgumentKind == ArgumentKind.DefaultValue || argument.Value.ConstantValue is { HasValue: true, Value: -1 })
            return false;
        var time = Resolved(model, argument.Value);
        if (time?.ConstantValue is { HasValue: true, Value: -1 })
            return false;
        return time is not IFieldReferenceOperation { Field.Name: "InfiniteTimeSpan" or "Infinite" } infinite
               || infinite.Field.ContainingType.ToDisplayString() != "System.Threading.Timeout";
    }

    /// <summary>
    /// A token handed to a wait that can end it: given, and not
    /// <c>CancellationToken.None</c> or <c>default</c>, the value resolved so a
    /// local holding it is read as what it holds.
    /// </summary>
    private static bool AToken(SemanticModel model, IArgumentOperation argument) =>
        argument.Parameter?.Type.ToDisplayString() == "System.Threading.CancellationToken"
        && argument.ArgumentKind != ArgumentKind.DefaultValue
        && Resolved(model, argument.Value) is not (IDefaultValueOperation or IObjectCreationOperation or IPropertyReferenceOperation { Property.Name: "None" });

    /// <summary>A call as written, with the <c>await</c> in front of it when there is one.</summary>
    private static string Written(InvocationExpressionSyntax call) => call.Parent is AwaitExpressionSyntax awaited ? awaited.ToString() : call.ToString();
}
