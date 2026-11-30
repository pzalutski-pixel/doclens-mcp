using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DocLensMcp.Tests;

/// <summary>
/// The source compiled, for the few rules a syntax tree cannot answer: which
/// type an expression has, whatever its spelling. <c>src</c> is compiled from
/// its files, the tests from theirs against the built <c>doclens</c> assembly,
/// each with the global usings its project declares and every assembly the
/// test host runs with. A planted file is added to a compilation of its own,
/// so a rule is proved against it without touching the tree every rule reads.
/// </summary>
internal static class SourceSemantics
{
    private static readonly Lazy<IReadOnlyList<MetadataReference>> _platform = new(() => References(includeProduct: false));
    private static readonly Lazy<IReadOnlyList<MetadataReference>> _withProduct = new(() => References(includeProduct: true));
    private static readonly Lazy<CSharpCompilation> _src = new(() => Compile("doclens", OutputKind.ConsoleApplication,
        SourceTree.Files.Select(f => f.Root.SyntaxTree).Append(GlobalUsings(ArchitectureTests.SourceRoot, "DocLensMcp")), _platform.Value));
    private static readonly Lazy<IReadOnlyList<SourceFile>> _tests = new(ParseTests);
    private static readonly Lazy<CSharpCompilation> _testCompilation = new(() => Compile("DocLensMcp.Tests", OutputKind.DynamicallyLinkedLibrary,
        _tests.Value.Select(f => f.Root.SyntaxTree).Append(GlobalUsings(TestsRoot, "DocLensMcp.Tests")), _withProduct.Value));

    internal static string TestsRoot => Path.Combine(TestCorpus.RepoRoot, "tests", "DocLensMcp.Tests");

    /// <summary>Every file under <c>src</c>, compiled together.</summary>
    internal static CSharpCompilation Src => _src.Value;

    /// <summary>Every file of the test project, compiled against the built product.</summary>
    internal static CSharpCompilation Tests => _testCompilation.Value;

    /// <summary>Every <c>.cs</c> file of the test project, <c>obj/</c>, <c>bin/</c> and <c>TestResults/</c> excluded, relative to its folder.</summary>
    internal static IReadOnlyList<SourceFile> TestFiles => _tests.Value;

    /// <summary><c>src</c> with a planted file added, parsed the way the tree is.</summary>
    internal static (CSharpCompilation Compilation, SourceFile File) SrcWith(string relative, string source)
    {
        var (compilation, files) = SrcWith((relative, source));
        return (compilation, files[0]);
    }

    /// <summary><c>src</c> with several planted files added together, so one can name what another declares.</summary>
    internal static (CSharpCompilation Compilation, IReadOnlyList<SourceFile> Files) SrcWith(params (string Relative, string Source)[] planted)
    {
        var files = planted.Select(p => new SourceFile(p.Relative, p.Relative, p.Source,
            (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(p.Source, _options, p.Relative).GetRoot())).ToList();
        return (Src.AddSyntaxTrees(files.Select(f => f.Root.SyntaxTree)), files);
    }

    /// <summary>The errors the compiler reports in one file of a compilation.</summary>
    internal static IReadOnlyList<string> Errors(CSharpCompilation compilation, SourceFile file) =>
        compilation.GetSemanticModel(file.Root.SyntaxTree).GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .ToList();

    /// <summary>
    /// Every node of a file whose type, or the type of the symbol it names or
    /// declares, is one of <paramref name="typeNames"/> — a written name, a
    /// <c>var</c>, a pattern's designation, a member's type — however the
    /// source spells its way there.
    /// </summary>
    internal static IEnumerable<(SyntaxNode Node, string Type)> ReferencesTo(CSharpCompilation compilation, SourceFile file,
        IReadOnlyCollection<string> typeNames)
    {
        var model = compilation.GetSemanticModel(file.Root.SyntaxTree);
        foreach (var node in file.Root.DescendantNodes())
        {
            ITypeSymbol? type = node switch
            {
                LiteralExpressionSyntax => null,
                ExpressionSyntax expression => model.GetTypeInfo(expression).Type
                                               ?? TypeOf(model.GetSymbolInfo(expression).Symbol),
                SingleVariableDesignationSyntax or VariableDeclaratorSyntax or ParameterSyntax or PropertyDeclarationSyntax
                    or MethodDeclarationSyntax => TypeOf(model.GetDeclaredSymbol(node)),
                _ => null
            };
            if (typeNames.FirstOrDefault(name => Named(type, name)) is { } found)
                yield return (node, found);
        }
    }

    /// <summary>The initializer a local is declared with, or null: what a rule reads a local as, when it reads through one.</summary>
    internal static ExpressionSyntax? Initializer(ILocalSymbol local) =>
        local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: var value } ? value : null;

    /// <summary>The type a symbol holds or returns.</summary>
    internal static ITypeSymbol? TypeOf(ISymbol? symbol) => symbol switch
    {
        ILocalSymbol local => local.Type,
        IParameterSymbol parameter => parameter.Type,
        IFieldSymbol field => field.Type,
        IPropertySymbol property => property.Type,
        IMethodSymbol method => method.ReturnType,
        ITypeSymbol type => type,
        _ => null
    };

    /// <summary>Whether a type is the one named, as a type or as the element of an array or a generic argument.</summary>
    private static bool Named(ITypeSymbol? type, string name) => type switch
    {
        null => false,
        IArrayTypeSymbol array => Named(array.ElementType, name),
        INamedTypeSymbol named => named.Name == name || named.TypeArguments.Any(a => Named(a, name)),
        _ => type.Name == name
    };

    private static readonly CSharpParseOptions _options = new(LanguageVersion.Preview, DocumentationMode.None);

    private static CSharpCompilation Compile(string assembly, OutputKind kind, IEnumerable<SyntaxTree> trees,
        IReadOnlyList<MetadataReference> references) =>
        CSharpCompilation.Create(assembly, trees, references, new CSharpCompilationOptions(kind, nullableContextOptions: NullableContextOptions.Enable));

    /// <summary>
    /// The global usings the project's build generated, read from its
    /// <c>obj</c> folder for the configuration the tests run in, so the
    /// compilation binds names as the build did.
    /// </summary>
    private static SyntaxTree GlobalUsings(string projectRoot, string assembly)
    {
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            ? "Release"
            : "Debug";
        var path = Path.Combine(projectRoot, "obj", configuration, "net10.0", $"{assembly}.GlobalUsings.g.cs");
        if (!File.Exists(path))
            throw new InvalidOperationException($"the build's global usings are not at {path}; build the {configuration} configuration first");
        return CSharpSyntaxTree.ParseText(File.ReadAllText(path), _options, path);
    }

    /// <summary>Every assembly the test host runs with, the product's own only when it is asked for.</summary>
    private static IReadOnlyList<MetadataReference> References(bool includeProduct)
    {
        var trusted = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return trusted
            .Where(path => Path.GetFileName(path) is var name && name != "DocLensMcp.Tests.dll" && (includeProduct || name != "doclens.dll"))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
    }

    private static IReadOnlyList<SourceFile> ParseTests()
    {
        var files = new List<SourceFile>();
        foreach (var path in Directory.EnumerateFiles(TestsRoot, "*.cs", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(TestsRoot, path).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal)
                || relative.StartsWith("TestResults/", StringComparison.Ordinal))
                continue;
            var text = File.ReadAllText(path);
            var tree = CSharpSyntaxTree.ParseText(text, _options, path);
            files.Add(new SourceFile(path, relative, text, (CompilationUnitSyntax)tree.GetRoot()));
        }
        return files;
    }
}
