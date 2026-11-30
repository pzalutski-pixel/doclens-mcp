using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DocLensMcp.Tests;

/// <summary>
/// One C# file of <c>src/</c> or of the test project, parsed once with the real C# parser. The
/// structural tests read the syntax tree, never the text through regexes, which ordinary layout walks
/// straight past: a second type on the same line, an attribute before the modifiers, a keyword split
/// across a concatenation.
/// </summary>
internal sealed class SourceFile
{
    internal SourceFile(string path, string relative, string text, CompilationUnitSyntax root)
    {
        Path = path;
        Relative = relative;
        Name = relative[(relative.LastIndexOf('/') + 1)..];
        Layer = relative.Contains('/', StringComparison.Ordinal) ? relative[..relative.IndexOf('/', StringComparison.Ordinal)] : "";
        Text = text;
        Root = root;
    }

    /// <summary>The absolute path on disk.</summary>
    internal string Path { get; }

    /// <summary>The path relative to its project folder, with forward slashes: <c>Tools/MapOperation.cs</c>.</summary>
    internal string Relative { get; }

    /// <summary>The file name alone: <c>MapOperation.cs</c>.</summary>
    internal string Name { get; }

    /// <summary>The layer folder, or the empty string for a file that sits directly in <c>src/</c>.</summary>
    internal string Layer { get; }

    internal string Text { get; }

    internal CompilationUnitSyntax Root { get; }

    /// <summary>Every node of a kind anywhere in the file, nested declarations included.</summary>
    internal IEnumerable<T> Nodes<T>() where T : SyntaxNode => Root.DescendantNodes().OfType<T>();

    /// <summary>Every type declared in the file — class, record, struct, interface, enum — nested ones too.</summary>
    internal IEnumerable<BaseTypeDeclarationSyntax> Types => Nodes<BaseTypeDeclarationSyntax>();

    /// <summary>The reference types declared in the file: classes and record classes, never a value type.</summary>
    internal IEnumerable<TypeDeclarationSyntax> ReferenceTypes => Types
        .OfType<TypeDeclarationSyntax>()
        .Where(type => type is ClassDeclarationSyntax
            || (type is RecordDeclarationSyntax record && !record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)));

    /// <summary>The 1-based line a node starts on, for a failure message that points somewhere.</summary>
    internal int LineOf(SyntaxNode node) => Root.SyntaxTree.GetLineSpan(node.Span).StartLinePosition.Line + 1;

    internal string Where(SyntaxNode node) => $"{Relative}:{LineOf(node)}";
}

/// <summary>
/// Every <c>src/**/*.cs</c> file, parsed once for the whole test run.
/// <c>obj/</c> and <c>bin/</c> are excluded: generated code is not the
/// architecture.
/// </summary>
internal static class SourceTree
{
    private static readonly Lazy<IReadOnlyList<SourceFile>> _cache = new(Parse, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static IReadOnlyList<SourceFile> Files => _cache.Value;

    internal static IEnumerable<SourceFile> InLayer(string layer) =>
        Files.Where(file => string.Equals(file.Layer, layer, StringComparison.Ordinal));

    internal static SourceFile Named(string relative) =>
        Files.Single(file => string.Equals(file.Relative, relative, StringComparison.Ordinal));

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> _returnTypes =
        new(MapReturnTypes, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<string>>>> _parameterTypes =
        new(MapParameterTypes, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<IReadOnlySet<string>> _declaredTypeNames =
        new(() => SourceTree.Files.SelectMany(f => f.Types).Select(t => t.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Every type name declared under <c>src/</c>, nested ones included.</summary>
    internal static IReadOnlySet<string> DeclaredTypeNames => _declaredTypeNames.Value;

    /// <summary>
    /// The declared return types of a member of a named type — the answer a
    /// name-only lookup cannot give, because <c>BeginImmediate</c> is declared
    /// on <c>CorpusStore</c> and on <c>ICorpusContext</c> and the two return
    /// different things. Empty when nothing under <c>src/</c> declares it.
    /// </summary>
    internal static IReadOnlyList<string> ReturnTypesOf(string typeName, string memberName) =>
        ReturnTypesByMemberName.TryGetValue(typeName + "." + memberName, out var types)
            ? types
            : Array.Empty<string>();

    /// <summary>The parameter lists of a method of a named type; empty when nothing declares it.</summary>
    internal static IReadOnlyList<IReadOnlyList<string>> ParametersOf(string typeName, string methodName) =>
        ParameterTypesByMethodName.TryGetValue(typeName + "." + methodName, out var declarations)
            ? declarations
            : Array.Empty<IReadOnlyList<string>>();

    /// <summary>
    /// Every method and property name declared under <c>src/</c>, mapped to
    /// the distinct simple names of the types it is declared to return. A name
    /// is not unique on its own, so the answer is every return type any
    /// declaration of that name has: a caller learns something only when they
    /// all agree.
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> ReturnTypesByMemberName => _returnTypes.Value;

    /// <summary>
    /// Every method name declared under <c>src/</c>, mapped to the parameter
    /// type lists of its declarations. <c>params</c> and optional parameters
    /// are listed as written; a caller matches by argument position.
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<string>>> ParameterTypesByMethodName =>
        _parameterTypes.Value;

    // Both maps are keyed twice: by the bare member name, and by
    // "DeclaringType.Member". The bare key answers "what does anything called
    // this return?"; the qualified key answers it for the one type a caller
    // could work out, which is the difference between reading ICorpusContext's
    // BeginImmediate and reading CorpusStore's.
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> MapReturnTypes()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var file in Files.Where(f => f.Layer.Length > 0))
        {
            foreach (var method in file.Nodes<MethodDeclarationSyntax>())
                Add(map, method.Identifier.ValueText, DeclaringTypeName(method), Syntactic.SimpleName(method.ReturnType));
            foreach (var property in file.Nodes<PropertyDeclarationSyntax>())
                Add(map, property.Identifier.ValueText, DeclaringTypeName(property), Syntactic.SimpleName(property.Type));
        }
        return map.ToDictionary(e => e.Key, e => (IReadOnlyList<string>)e.Value, StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<string>>> MapParameterTypes()
    {
        var map = new Dictionary<string, List<IReadOnlyList<string>>>(StringComparer.Ordinal);
        foreach (var file in Files.Where(f => f.Layer.Length > 0))
        {
            foreach (var method in file.Nodes<MethodDeclarationSyntax>())
            {
                var parameters = method.ParameterList.Parameters
                    .Select(parameter => Syntactic.SimpleName(parameter.Type) ?? "")
                    .ToList();
                foreach (var key in Keys(method.Identifier.ValueText, DeclaringTypeName(method)))
                {
                    if (!map.TryGetValue(key, out var declarations))
                        map[key] = declarations = new List<IReadOnlyList<string>>();
                    declarations.Add(parameters);
                }
            }
        }
        return map.ToDictionary(e => e.Key, e => (IReadOnlyList<IReadOnlyList<string>>)e.Value, StringComparer.Ordinal);
    }

    private static string? DeclaringTypeName(SyntaxNode member) =>
        member.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;

    private static IEnumerable<string> Keys(string name, string? declaringType)
    {
        yield return name;
        if (declaringType != null)
            yield return declaringType + "." + name;
    }

    private static void Add(Dictionary<string, List<string>> map, string name, string? declaringType, string? type)
    {
        if (type == null)
            return;
        foreach (var key in Keys(name, declaringType))
        {
            if (!map.TryGetValue(key, out var types))
                map[key] = types = new List<string>();
            if (!types.Contains(type, StringComparer.Ordinal))
                types.Add(type);
        }
    }

    private static IReadOnlyList<SourceFile> Parse()
    {
        var root = ArchitectureTests.SourceRoot;
        var options = new CSharpParseOptions(LanguageVersion.Preview, DocumentationMode.None);
        var files = new List<SourceFile>();
        var broken = new List<string>();

        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal))
                continue;

            var text = System.IO.File.ReadAllText(path);
            var tree = CSharpSyntaxTree.ParseText(text, options, path);
            foreach (var error in tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                broken.Add($"{relative}: {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
            }
            files.Add(new SourceFile(path, relative, text, (CompilationUnitSyntax)tree.GetRoot()));
        }

        if (broken.Count > 0)
        {
            // Every structural test reads this tree; a file the parser cannot read
            // is a file none of them can police, so the whole scan stops here.
            throw new InvalidOperationException(
                "src/ does not parse, so the structural scan cannot be trusted:\n" + string.Join("\n", broken));
        }
        if (files.Count == 0)
            throw new InvalidOperationException($"no sources found under {root}");
        return files;
    }
}

/// <summary>
/// The syntactic questions the structural tests ask that the parser does not
/// answer directly: what a string expression evaluates to, and what type a
/// target-typed <c>new()</c> is creating.
/// </summary>
internal static class Syntactic
{
    /// <summary>
    /// Every compile-time string a file holds: each literal (quoted, verbatim
    /// or raw), each text run of an interpolated string, the whole text of an
    /// interpolated string, and the value of every literal-only <c>+</c> chain
    /// — so <c>"PRAG" + "MA foo"</c> is read as the one word it becomes.
    /// </summary>
    internal static IEnumerable<(string Value, SyntaxNode Node)> StringConstants(SourceFile file)
    {
        foreach (var literal in file.Nodes<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression)))
            yield return (literal.Token.ValueText, literal);

        foreach (var interpolated in file.Nodes<InterpolatedStringExpressionSyntax>())
        {
            var runs = interpolated.Contents.OfType<InterpolatedStringTextSyntax>().ToList();
            foreach (var run in runs)
                yield return (run.TextToken.ValueText, run);
            if (runs.Count > 1)
                yield return (string.Concat(runs.Select(r => r.TextToken.ValueText)), interpolated);
        }

        foreach (var sum in file.Nodes<BinaryExpressionSyntax>().Where(b => b.IsKind(SyntaxKind.AddExpression)))
        {
            var value = ConstantString(sum, file);
            if (value != null)
                yield return (value, sum);
        }
    }

    /// <summary>
    /// The value of a string expression built only from compile-time strings, or null. A
    /// <c>const string</c> field declared in the same file counts, so
    /// <c>const string Verb = "SEL" + "ECT"; … Verb + " * FROM t"</c> reads as the word it becomes. The
    /// fold is file-local and syntactic, so a constant from another file is unknown.
    /// </summary>
    internal static string? ConstantString(ExpressionSyntax expression, SourceFile? file = null) => expression switch
    {
        ParenthesizedExpressionSyntax parens => ConstantString(parens.Expression, file),
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => literal.Token.ValueText,
        BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression) =>
            ConstantString(sum.Left, file) is { } left && ConstantString(sum.Right, file) is { } right ? left + right : null,
        IdentifierNameSyntax name => ConstStringField(name.Identifier.ValueText, file),
        MemberAccessExpressionSyntax member => ConstStringField(member.Name.Identifier.ValueText, file),
        _ => null
    };

    /// <summary>
    /// The value of a <c>const string</c> field of that name declared in the
    /// file, or null. Two declarations of the same name in one file would be
    /// ambiguous, so neither is used.
    /// </summary>
    private static string? ConstStringField(string name, SourceFile? file)
    {
        if (file == null)
            return null;
        var values = file.Nodes<FieldDeclarationSyntax>()
            .Where(field => field.Modifiers.Any(SyntaxKind.ConstKeyword))
            .SelectMany(field => field.Declaration.Variables
                .Where(variable => variable.Identifier.ValueText == name && variable.Initializer != null)
                .Select(variable => ConstantString(variable.Initializer!.Value)))
            .Where(value => value != null)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return values.Count == 1 ? values[0] : null;
    }

    /// <summary>
    /// The type name an object creation names, without a semantic model:
    /// the written type for <c>new Foo()</c>, and for a target-typed
    /// <c>new()</c> the type the surrounding declaration already wrote down —
    /// a variable's type, a field or property's type, a cast, or the return
    /// type of the member it is returned from.
    /// </summary>
    internal static string? CreatedTypeName(BaseObjectCreationExpressionSyntax creation) => creation switch
    {
        ObjectCreationExpressionSyntax explicitly => SimpleName(explicitly.Type),
        _ => SimpleName(TargetType(creation))
    };

    private static TypeSyntax? TargetType(SyntaxNode node)
    {
        for (var current = node.Parent; current != null; current = current.Parent)
        {
            switch (current)
            {
                case CastExpressionSyntax cast:
                    return cast.Type;
                case VariableDeclarationSyntax declaration:
                    return declaration.Type;
                case PropertyDeclarationSyntax property:
                    return property.Type;
                case ArrowExpressionClauseSyntax or ReturnStatementSyntax or EqualsValueClauseSyntax
                    or VariableDeclaratorSyntax or AccessorDeclarationSyntax:
                    continue; // the declaration below still carries the type
                case MethodDeclarationSyntax method:
                    return method.ReturnType;
                case ArrayCreationExpressionSyntax array:
                    return array.Type.ElementType;
                case ParameterSyntax parameter:
                    return parameter.Type;
                // A `new()` handed to a method is that method's parameter type.
                // Nothing writes the type down at the call site, so it is read
                // off the declaration the name resolves to, by position.
                case ArgumentSyntax argument when argument.Parent is ArgumentListSyntax list
                        && list.Parent is InvocationExpressionSyntax invocation:
                    return ParameterTypeAt(invocation, list.Arguments.IndexOf(argument));
                // A lambda is a factory written inline, and what it hands back is the delegate's result
                // type, the last type argument of the `Func<…, T>` the declaration wrote down. Without this
                // case, `Func<ICorpusContextProvider, CorpusUnits> f = c => new(c);` would build a
                // service with no type written down.
                case LambdaExpressionSyntax or AnonymousMethodExpressionSyntax:
                    return DelegateResultType(current);
                // A `new()` nested inside another expression is that expression's
                // business, not the declaration's: refuse to guess rather than
                // attribute it to whatever type the statement happens to name.
                case BaseObjectCreationExpressionSyntax or AnonymousObjectCreationExpressionSyntax
                    or InvocationExpressionSyntax
                    or BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax or LocalFunctionStatementSyntax:
                    return null;
            }
        }
        return null;
    }

    /// <summary>
    /// What a lambda or an anonymous method hands back, read off the delegate
    /// type its own declaration wrote down: the last type argument of
    /// <c>Func&lt;…, T&gt;</c> is the <c>T</c>. A delegate type nobody writes
    /// down — a lambda handed to a method declared nowhere under <c>src/</c> —
    /// resolves to nothing rather than to a guess.
    /// </summary>
    private static TypeSyntax? DelegateResultType(SyntaxNode lambda) =>
        TargetType(lambda) is GenericNameSyntax generic && generic.TypeArgumentList.Arguments.Count > 0
            ? generic.TypeArgumentList.Arguments[^1]
            : null;

    /// <summary>
    /// The declared type of the parameter at this position of the method being
    /// invoked, looked up by name among the methods declared under <c>src/</c>.
    /// The lookup is syntactic, so a name several methods share can disagree:
    /// when the candidates name one type it is that type, and when they do not
    /// but one of them takes a <c>ResponseMetadata</c> there, that is the
    /// answer — the rule that builds the completeness block in one place reads
    /// this, and a <c>new()</c> that might be one has to be looked at.
    /// </summary>
    private static TypeSyntax? ParameterTypeAt(InvocationExpressionSyntax invocation, int position)
    {
        var name = InvokedName(invocation);
        if (name == null || position < 0)
            return null;
        var declarations = Declarations(invocation, name);
        if (declarations.Count == 0)
            return null;

        var candidates = declarations
            .Select(parameters => ParameterNameAt(parameters, position))
            .Where(type => !string.IsNullOrEmpty(type))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (candidates.Count == 0)
            return null;
        var resolved = candidates.Count == 1
            ? candidates[0]
            : candidates.FirstOrDefault(type => type == "ResponseMetadata");
        return resolved == null ? null : SyntaxFactory.ParseTypeName(resolved);
    }

    /// <summary>The name a call invokes, or null when it is not one member.</summary>
    internal static string? InvokedName(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        GenericNameSyntax generic => generic.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        _ => null
    };

    /// <summary>
    /// The declarations a call could resolve to: the ones on the type the
    /// receiver names, when that type can be read off the source, and
    /// otherwise every declaration of the bare name.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<string>> Declarations(InvocationExpressionSyntax invocation, string name)
    {
        if (ReceiverTypeName(invocation) is { } receiver)
        {
            var onType = SourceTree.ParametersOf(receiver, name);
            if (onType.Count > 0)
                return onType;
        }
        return SourceTree.ParameterTypesByMethodName.TryGetValue(name, out var all)
            ? all
            : Array.Empty<IReadOnlyList<string>>();
    }

    /// <summary>
    /// The type a call's receiver has, read syntactically: the type itself when
    /// the receiver names one declared under <c>src/</c> (a static call), and
    /// otherwise the declared type of the member it names, when every
    /// declaration of that member name agrees. <c>Corpus</c> is a property
    /// returning <c>ICorpusContext</c>, so <c>Corpus.BeginImmediate()</c> is
    /// read on <c>ICorpusContext</c> and not on every type with a method of
    /// that name.
    /// </summary>
    internal static string? ReceiverTypeName(InvocationExpressionSyntax invocation, SourceFile? file = null)
    {
        // No receiver at all, or `this.`: the call is on the type it is written in.
        if (invocation.Expression is IdentifierNameSyntax or GenericNameSyntax)
            return EnclosingTypeName(invocation);
        if (invocation.Expression is not MemberAccessExpressionSyntax access)
            return null;
        if (access.Expression is ThisExpressionSyntax)
            return EnclosingTypeName(invocation);
        // `new Foo(x).Run()` names its receiver's type at the call site; without
        // this the call falls back to every declaration of the bare member name,
        // which makes a name as common as `Run` ambiguous.
        if (access.Expression is ObjectCreationExpressionSyntax creation)
            return Syntactic.SimpleName(creation.Type);
        var receiver = access.Expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => null
        };
        if (receiver == null)
            return null;
        if (SourceTree.DeclaredTypeNames.Contains(receiver))
            return receiver;
        if (file != null && DeclaredTypeOf(file, receiver) is { } local)
            return local;
        return SourceTree.ReturnTypesByMemberName.TryGetValue(receiver, out var types) && types.Count == 1
            ? types[0]
            : null;
    }

    private static string? EnclosingTypeName(SyntaxNode node) =>
        node.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;

    /// <summary>
    /// The type a name is declared with in this file — a field, a property, a
    /// parameter or a typed local — when every declaration of that name agrees.
    /// It is how <c>_store.BeginImmediate()</c> is read on <c>CorpusStore</c>
    /// rather than on whatever else declares a method of that name.
    /// </summary>
    private static string? DeclaredTypeOf(SourceFile file, string name)
    {
        var types = new List<string>();
        foreach (var field in file.Nodes<FieldDeclarationSyntax>())
        {
            foreach (var variable in field.Declaration.Variables)
            {
                if (variable.Identifier.ValueText == name && SimpleName(field.Declaration.Type) is { } type)
                    types.Add(type);
            }
        }
        foreach (var property in file.Nodes<PropertyDeclarationSyntax>())
        {
            if (property.Identifier.ValueText == name && SimpleName(property.Type) is { } type)
                types.Add(type);
        }
        foreach (var parameter in file.Nodes<ParameterSyntax>())
        {
            if (parameter.Identifier.ValueText == name && SimpleName(parameter.Type) is { } type)
                types.Add(type);
        }
        foreach (var declaration in file.Nodes<VariableDeclarationSyntax>().Where(d => !d.Type.IsVar))
        {
            foreach (var variable in declaration.Variables)
            {
                if (variable.Identifier.ValueText == name && SimpleName(declaration.Type) is { } type)
                    types.Add(type);
            }
        }
        var distinct = types.Distinct(StringComparer.Ordinal).ToList();
        return distinct.Count == 1 ? distinct[0] : null;
    }

    /// <summary>The parameter type at a position, or null past the last parameter.</summary>
    private static string? ParameterNameAt(IReadOnlyList<string> parameters, int position)
    {
        if (parameters.Count == 0)
            return null;
        return position < parameters.Count ? parameters[position] : null;
    }

    /// <summary>
    /// Every <c>using X = A.B.C;</c> in a file, as the alias mapped to the dotted name it stands for. A
    /// scan of written names sees only the alias, so
    /// <c>using Alias = Microsoft.Data.Sqlite.SqliteTransaction;</c> would hide the driver's transaction
    /// in a tool's signature; resolved, the alias is as visible as what it names.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> UsingAliases(SourceFile file)
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var directive in file.Nodes<UsingDirectiveSyntax>())
        {
            if (directive.Alias is { } alias && directive.NamespaceOrType is { } target)
                aliases[alias.Name.Identifier.ValueText] = target.ToString();
        }
        return aliases;
    }

    /// <summary>The type an alias target names: <c>A.B.C</c> is <c>C</c>, <c>A.B.List&lt;int&gt;</c> is <c>List</c>.</summary>
    internal static string AliasedTypeName(string target) => SimpleName(SyntaxFactory.ParseTypeName(target)) ?? target;

    /// <summary>The bare name of a type as written: <c>List&lt;Foo&gt;</c> is <c>List</c>, <c>A.B</c> is <c>B</c>.</summary>
    internal static string? SimpleName(TypeSyntax? type) => type switch
    {
        null => null,
        IdentifierNameSyntax name => name.Identifier.ValueText,
        GenericNameSyntax generic => generic.Identifier.ValueText,
        PredefinedTypeSyntax predefined => predefined.Keyword.ValueText,
        QualifiedNameSyntax qualified => SimpleName(qualified.Right),
        NullableTypeSyntax nullable => SimpleName(nullable.ElementType),
        AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
        _ => null
    };

    /// <summary>
    /// The identifiers a file writes as code: literals and comments are not
    /// tokens of this kind, and a name after a '.' is a member, not a type.
    /// </summary>
    internal static IEnumerable<SyntaxToken> TypeNameCandidates(SourceFile file)
    {
        SyntaxToken previous = default;
        foreach (var token in file.Root.DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.IdentifierToken) && !previous.IsKind(SyntaxKind.DotToken)
                && token.ValueText.Length > 0 && char.IsUpper(token.ValueText[0]))
            {
                yield return token;
            }
            previous = token;
        }
    }

    /// <summary>Every <c>DocLensMcp.&lt;Layer&gt;</c> a file names, in code (never in a comment or a literal).</summary>
    internal static IEnumerable<(string Layer, SyntaxToken Token)> QualifiedLayerReferences(SourceFile file)
    {
        var tokens = file.Root.DescendantTokens().ToList();
        for (var i = 0; i + 2 < tokens.Count; i++)
        {
            if (tokens[i].IsKind(SyntaxKind.IdentifierToken) && tokens[i].ValueText == "DocLensMcp"
                && tokens[i + 1].IsKind(SyntaxKind.DotToken) && tokens[i + 2].IsKind(SyntaxKind.IdentifierToken))
            {
                yield return (tokens[i + 2].ValueText, tokens[i + 2]);
            }
        }
    }
}
