using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DocLensMcp.Tests;

/// <summary>
/// The layer dependency matrix, enforced over the sources.
/// Every layer is a folder under src/ with its own namespace; a file in a
/// layer may name a type from its own layer or from a layer it is allowed to
/// depend on, and nothing else. SQL exists only in Storage.
///
/// Everything here reads <see cref="SourceTree"/> — the real C# parser — and
/// not a regex: a regex reads the *layout* of a file, so a second type on the
/// same line, an attribute before the modifiers or a keyword split across a
/// concatenation walks straight past it. A syntax tree sees the declaration.
/// </summary>
public partial class ArchitectureTests
{
    // Each layer and the layers it may depend on. Domain and Configuration are leaves.
    private static readonly Dictionary<string, string[]> _allowed = new(StringComparer.Ordinal)
    {
        ["Domain"] = Array.Empty<string>(),
        ["Configuration"] = Array.Empty<string>(),
        ["Contracts"] = new[] { "Domain" },
        ["Storage"] = new[] { "Domain" },
        ["Ingestion"] = new[] { "Domain", "Storage", "Configuration" },
        ["Providers"] = new[] { "Domain", "Configuration" },
        ["Application"] = new[] { "Domain", "Configuration", "Contracts", "Storage", "Ingestion", "Providers" },
        ["Tools"] = new[] { "Domain", "Configuration", "Contracts", "Application" },
        ["Protocol"] = new[] { "Domain", "Configuration", "Contracts", "Tools" },
        ["Eval"] = new[] { "Domain", "Configuration", "Contracts", "Application", "Tools" }
    };

    /// <summary>
    /// The matrix these tests enforce. The README sentence that names the layers restates it,
    /// so that sentence is compared against this.
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> Allowed => _allowed;

    /// <summary>The driver types that are Storage's business, whoever declares them.</summary>
    private static readonly string[] _storageDriverTypes =
        { "SqliteTransaction", "SqliteConnection", "SqliteCommand", "SqliteDataReader", "SqliteException" };

    /// <summary>The driver's own namespace; aliasing into it is naming Storage.</summary>
    private const string StorageDriverNamespace = "Microsoft.Data.Sqlite";

    internal static string SourceRoot => Path.Combine(TestCorpus.RepoRoot, "src");

    /// <summary>
    /// Two files sit outside every layer, and the layer scan therefore never
    /// reads them: <c>Program.cs</c>, which is the process, and
    /// <c>Composition.cs</c>, which is the one place allowed to name every
    /// layer at once because building the object graph is what it is for. The
    /// exemption is the absence of a folder, so it is locked by name here: a
    /// third file dropped into <c>src/</c> would quietly escape the matrix.
    /// </summary>
    [Fact]
    public void TheRootNamespace_IsExactlyProgramAndComposition()
    {
        SourceTree.Files.Where(f => f.Layer.Length == 0).Select(f => f.Relative)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Should().Equal(new[] { "Composition.cs", "Program.cs" },
                "only the process and the composition root live outside the layers; "
                + "everything else is in a layer and answers to the matrix");

        // And they really are outside it: no layer folder is named after them.
        _allowed.Keys.Should().NotContain(new[] { "Composition.cs", "Program.cs" });
    }

    [Fact]
    public void EveryLayerFolder_IsInTheMatrix()
    {
        var folders = Directory.EnumerateDirectories(SourceRoot)
            .Select(Path.GetFileName)
            .Where(name => name is not ("bin" or "obj"))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        folders.Should().Equal("Application", "Configuration", "Contracts", "Domain", "Eval", "Ingestion", "Protocol", "Providers",
            "Storage", "Tools");
        _allowed.Keys.OrderBy(k => k, StringComparer.Ordinal).Should().Equal(folders);
    }

    [Fact]
    public void EveryFile_DeclaresTheNamespaceOfItsFolder()
    {
        foreach (var layer in _allowed.Keys)
        {
            foreach (var file in SourceTree.InLayer(layer))
            {
                var declared = file.Root.Members.OfType<FileScopedNamespaceDeclarationSyntax>().SingleOrDefault();
                declared.Should().NotBeNull($"{file.Relative} must declare exactly one file-scoped namespace");
                // The layer's own namespace, or one nested under it whose every
                // part is a folder on the way to the file: Ingestion/Text holds
                // DocLensMcp.Ingestion.Text, and nothing else may.
                var folders = file.Relative.Split('/')[..^1];
                var allowedNames = Enumerable.Range(1, folders.Length)
                    .Select(n => "DocLensMcp." + string.Join('.', folders[..n])).ToList();
                declared!.Name.ToString().Should().BeOneOf(allowedNames,
                    $"{file.Relative} lives in src/{string.Join('/', folders)}");
            }
        }
    }

    /// <summary>
    /// One name, one owner. The scan walks every <c>BaseTypeDeclarationSyntax</c>
    /// — class, record, struct, interface and enum, nested ones included, and
    /// two declarations written on the same line just as readily as two on
    /// separate lines, because the parser reads declarations rather than lines.
    /// </summary>
    [Fact]
    public void EveryTypeName_IsDeclaredInExactlyOneLayer()
    {
        var declarations = DeclarationsByName();
        declarations.Should().NotBeEmpty("the scan must actually find the source types");
        declarations.Should().ContainKey("DepthGuard", "the scan reaches nested types, not only the file's first one");

        var duplicated = declarations
            .Where(entry => entry.Value.Count > 1)
            .Select(entry => $"{entry.Key}: {string.Join(", ", entry.Value)}")
            .OrderBy(entry => entry, StringComparer.Ordinal)
            .ToList();

        duplicated.Should().BeEmpty(
            "one name, one owner: a type name declared twice makes the dependency scan ambiguous "
            + "and the architecture unreadable:\n" + string.Join("\n", duplicated));

        var owners = TypesByName();
        owners.Should().ContainKey("CorpusCatalog").And.ContainKey("UnitRepository").And.ContainKey("MapOperation");
        owners["CorpusCatalog"].Should().Be("Application");
        owners["UnitRepository"].Should().Be("Storage");
        owners["MapOperation"].Should().Be("Tools");
        owners["SearchResponse"].Should().Be("Contracts");
    }

    /// <summary>
    /// A layer names types from its own layer and from the layers it may depend
    /// on, and nothing else. Three forms of naming are read, because all three
    /// are ways in: the qualified name or import (<c>DocLensMcp.Storage</c>), the
    /// written type name — the SQLite driver's own types counting as Storage's,
    /// the same list the <c>var</c> rule refuses — and the alias, which is a
    /// second name for a type that no scan of written names could see. A
    /// <c>using Alias = Microsoft.Data.Sqlite.SqliteTransaction;</c> in a tool,
    /// with <c>Alias</c> then written as a parameter type, walks past every
    /// one of these rules unless the directive is resolved.
    /// </summary>
    [Fact]
    public void NoLayer_NamesATypeFromALayerItMayNotDependOn()
    {
        var owners = TypesByName();
        var violations = new List<string>();

        foreach (var (layer, allowed) in _allowed)
        {
            var visible = new HashSet<string>(allowed, StringComparer.Ordinal) { layer };
            foreach (var file in SourceTree.InLayer(layer))
            {
                // Both forms of naming another layer: the import and the qualified name.
                foreach (var (referenced, _) in Syntactic.QualifiedLayerReferences(file))
                {
                    if (_allowed.ContainsKey(referenced) && !visible.Contains(referenced))
                        violations.Add($"{file.Relative}: names DocLensMcp.{referenced}");
                }

                // An alias to a namespace this layer may not name is that
                // namespace, written once and used under another name.
                var aliases = Syntactic.UsingAliases(file);
                foreach (var (alias, target) in aliases)
                {
                    if (LayerOfNamespace(target) is { } aliased && !visible.Contains(aliased))
                        violations.Add($"{file.Relative}: `using {alias} = {target};` names {aliased}");
                }

                foreach (var token in Syntactic.TypeNameCandidates(file))
                {
                    var named = aliases.TryGetValue(token.ValueText, out var target)
                        ? Syntactic.AliasedTypeName(target)
                        : token.ValueText;
                    var owner = OwnerOf(named, owners);
                    if (owner == null || visible.Contains(owner))
                        continue;
                    violations.Add(string.Equals(named, token.ValueText, StringComparison.Ordinal)
                        ? $"{file.Relative}: names {owner}.{named}"
                        : $"{file.Relative}: names {owner}.{named} through the alias {token.ValueText}");
                }
            }
        }

        violations.Distinct().Should().BeEmpty(
            "a layer names only its own layer and the layers it may depend on:\n" + string.Join("\n", violations.Distinct()));
    }

    /// <summary>
    /// The same rule, over the types a file never writes down. <c>var tx =
    /// corpus.Require().BeginImmediate()</c> names nothing, so if it held
    /// <c>Microsoft.Data.Sqlite.SqliteTransaction</c> the storage driver would be in the hands
    /// of Tools, invisible to a scan of written names. Every <c>var</c> is read as the compiler
    /// binds it: the type it holds, each of that type's type arguments and an array's element,
    /// so <c>corpus.Get&lt;SqliteConnection&gt;()</c> is the connection it holds and
    /// <c>JsonDocument.Parse(…)</c> the platform's document, not a source method of the same
    /// name. The driver's own types count as Storage's: they are what Storage exists to keep to
    /// itself.
    /// </summary>
    [Fact]
    public void NoVarInALayer_HoldsATypeFromALayerThatLayerMayNotName()
    {
        var violations = _allowed.Keys
            .SelectMany(layer => SourceTree.InLayer(layer).SelectMany(file => VarsOutsideTheMatrix(SourceSemantics.Src, file, layer)))
            .Distinct().ToList();

        violations.Should().BeEmpty(
            "a var is still a type, and the dependency matrix does not care whether it was written down:\n"
            + string.Join("\n", violations));

        // The scan is only meaningful while it really resolves a var, such as
        // the content a tool is handed by a query.
        var resolved = SourceTree.InLayer("Tools").SelectMany(file => VarTypes(SourceSemantics.Src, file)).Select(v => v.Type.Name).ToList();
        resolved.Should().Contain("ResolvedContent",
            "get holds what the content resolver returns, a type from Application, and the scan sees what it is");
        resolved.Should().NotContain("SqliteTransaction");
    }

    /// <summary>
    /// A var holds what the compiler binds it to. A
    /// <c>var document = JsonDocument.Parse(…)</c> in Configuration is not read as
    /// every source method named <c>Parse</c>, Ingestion's and Storage's among
    /// them, and refused; it holds the platform's document. A Storage type a
    /// tool holds through a call, a tuple or a generic argument is found.
    /// </summary>
    [Theory]
    [InlineData("Configuration/Planted.cs", "class P { static int M(string body) { using var document = System.Text.Json.JsonDocument.Parse(body); return 1; } }", "")]
    [InlineData("Tools/Planted.cs", "class P { static void M(ICorpusContextProvider corpus) { using var tx = corpus.Require().BeginImmediate(); tx.Commit(); } }", "")]
    [InlineData("Tools/Planted.cs", "class P { static void M(ICorpusContextProvider corpus) { var open = corpus.Require(); } }", "Storage.ICorpusContext")]
    [InlineData("Tools/Planted.cs", "class P { static void M(ICorpusContextProvider corpus) { var pair = (corpus.Require().Units, 1); } }",
        "Storage.UnitRepository")]
    [InlineData("Tools/Planted.cs", "class P { static void M(ICorpusContextProvider corpus) { var all = new[] { corpus.Require() }.ToList(); } }",
        "Storage.ICorpusContext")]
    public void AVar_IsReadAsTheCompilerBindsIt(string relative, string source, string held)
    {
        var (compilation, planted) = SourceSemantics.SrcWith(relative, "using DocLensMcp.Application; using DocLensMcp.Storage;\n" + source);
        SourceSemantics.Errors(compilation, planted).Should().BeEmpty("the plant is code that builds");

        VarsOutsideTheMatrix(compilation, planted, relative.Split('/')[0]).Select(v => v[(v.IndexOf("var holds ", StringComparison.Ordinal) + 10)..])
            .Should().Equal(held.Length == 0 ? Array.Empty<string>() : new[] { held }, source);
    }

    /// <summary>Every var in a file of <paramref name="layer"/> that holds a type the layer may not name, once per line.</summary>
    private static IEnumerable<string> VarsOutsideTheMatrix(CSharpCompilation compilation, SourceFile file, string layer)
    {
        var visible = new HashSet<string>(_allowed[layer], StringComparer.Ordinal) { layer };
        return VarTypes(compilation, file)
            .Select(v => (v.Node, v.Type, Owner: LayerOfNamespace(v.Type.ContainingNamespace?.ToDisplayString() ?? "")))
            .Where(v => v.Owner != null && !visible.Contains(v.Owner))
            .Select(v => $"{file.Where(v.Node)}: var holds {v.Owner}.{v.Type.Name}")
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>Each named type a <c>var</c> in a file holds, as the compiler binds it: the type, its type arguments and an array's element.</summary>
    private static IEnumerable<(SyntaxNode Node, INamedTypeSymbol Type)> VarTypes(CSharpCompilation compilation, SourceFile file)
    {
        var model = compilation.GetSemanticModel(file.Root.SyntaxTree);
        return file.Nodes<IdentifierNameSyntax>().Where(name => name.IsVar)
            .SelectMany(name => Constituents(model.GetTypeInfo(name).Type).Select(type => ((SyntaxNode)name, type)));
    }

    private static IEnumerable<INamedTypeSymbol> Constituents(ITypeSymbol? type) => type switch
    {
        IArrayTypeSymbol array => Constituents(array.ElementType),
        INamedTypeSymbol named => new[] { named }.Concat(named.TypeArguments.SelectMany(Constituents)),
        _ => Enumerable.Empty<INamedTypeSymbol>()
    };

    /// <summary>
    /// The minimum the rule above rests on, stated on its own so it cannot be
    /// weakened by a change to the resolver: nothing reachable through the open
    /// corpus hands back a type from the SQLite driver. <c>ICorpusContext</c>,
    /// the <c>OpenedCorpus</c> that implements it, and the
    /// <c>ICorpusContextProvider</c> a tool holds, with the
    /// <c>CorpusContextHolder</c> behind it, are the whole surface
    /// everything above Storage has, so this is the boundary.
    /// </summary>
    [Fact]
    public void NoMemberOfTheCorpusContext_HandsOutATypeFromTheSqliteDriver()
    {
        var surfaces = new[]
        {
            SourceTree.Named("Storage/ICorpusContext.cs"),
            SourceTree.Named("Application/OpenedCorpus.cs"),
            SourceTree.Named("Application/ICorpusContextProvider.cs"),
            SourceTree.Named("Application/CorpusContextHolder.cs")
        };
        var handed = new List<string>();

        foreach (var surface in surfaces)
        {
            foreach (var method in surface.Nodes<MethodDeclarationSyntax>())
            {
                if (Syntactic.SimpleName(method.ReturnType) is { } name && name.StartsWith("Sqlite", StringComparison.Ordinal))
                    handed.Add($"{surface.Where(method)}: {method.Identifier.ValueText}() returns {name}");
            }
            foreach (var property in surface.Nodes<PropertyDeclarationSyntax>())
            {
                if (Syntactic.SimpleName(property.Type) is { } name && name.StartsWith("Sqlite", StringComparison.Ordinal))
                    handed.Add($"{surface.Where(property)}: {property.Identifier.ValueText} is a {name}");
            }
        }

        handed.Should().BeEmpty(
            "the open corpus is the only surface above Storage, so the driver stops here:\n" + string.Join("\n", handed));

        // BeginImmediate returns the wrapper, not the driver's transaction, on each of
        // the two names a caller can reach it by.
        SourceTree.ReturnTypesOf("ICorpusContext", "BeginImmediate").Should().Equal(new[] { "CorpusTransaction" });
        SourceTree.ReturnTypesOf("OpenedCorpus", "BeginImmediate").Should().Equal(new[] { "CorpusTransaction" });
        SourceTree.ReturnTypesOf("CorpusStore", "BeginImmediate").Should().Equal(new[] { "SqliteTransaction" },
            "Storage speaks the driver's language; it just does not hand it out");
    }

    [Fact]
    public void Protocol_KnowsNothingOfApplicationStorageOrIngestion()
    {
        var owners = TypesByName();
        var forbidden = new[] { "Application", "Storage", "Ingestion" };
        var found = new List<string>();

        foreach (var file in SourceTree.InLayer("Protocol"))
        {
            foreach (var token in Syntactic.TypeNameCandidates(file))
            {
                if (owners.TryGetValue(token.ValueText, out var owner) && forbidden.Contains(owner))
                    found.Add($"{file.Name} names {owner}.{token.ValueText}");
            }
            foreach (var (layer, _) in Syntactic.QualifiedLayerReferences(file))
            {
                forbidden.Should().NotContain(layer, $"{file.Name} must not import DocLensMcp.{layer}");
            }
        }

        found.Should().BeEmpty("nothing in Protocol knows a table, a pipeline or a connector exists:\n" + string.Join("\n", found));
    }

    /// <summary>
    /// A query is written in src/Storage or nowhere — DDL and PRAGMA
    /// included, since creating a table or changing a connection's mode is as
    /// much a storage decision as reading one. SQL only ever reaches SQLite
    /// through a string, so the scan reads the *strings* a file holds: every
    /// literal (quoted, verbatim or raw), every text run of an interpolated
    /// string, and the value of every literal-only <c>+</c> chain, so that
    /// <c>"PRAG" + "MA journal_mode=WAL"</c> is read as the word it becomes.
    /// Matching is word-bounded and case-sensitive: <c>SELECT</c> is SQL,
    /// <c>Select</c> is LINQ.
    /// </summary>
    [Fact]
    public void SqlKeywords_AppearOnlyUnderSrcStorage()
    {
        var offenders = new List<string>();

        foreach (var file in SourceTree.Files.Where(f => f.Layer != "Storage"))
        {
            foreach (var keyword in SqlKeywordsIn(file))
                offenders.Add($"{file.Relative}: {keyword}");
        }

        offenders.Distinct().Should().BeEmpty("a query is written in src/Storage or nowhere:\n"
            + string.Join("\n", offenders.Distinct()));

        // PRAGMA and the DDL are storage decisions too, and Storage is where they are made: the store opens the index
        // and the schema declares it; the vector cache opens and declares its own file.
        SourceTree.InLayer("Storage").Where(f => SqlKeywordsIn(f).Contains("PRAGMA")).Select(f => f.Name)
            .Should().BeEquivalentTo("CorpusStore.cs", "VectorCacheStore.cs");
        SourceTree.InLayer("Storage").Where(f => SqlKeywordsIn(f).Contains("CREATE")).Select(f => f.Name)
            .Should().BeEquivalentTo("CorpusSchema.cs", "VectorCacheStore.cs");

        // The rule is only meaningful while Storage does hold the queries.
        var storageSql = SourceTree.InLayer("Storage").Count(f => SqlKeywordsIn(f).Contains("SELECT"));
        storageSql.Should().Be(8, "exactly these files under src/Storage hold a SELECT: the three "
            + "repositories that query a table group (Source, Unit, Embedding), CorpusStore, which probes sqlite_master "
            + "and reads meta, VectorCache, which reads its leases, VectorCacheStore, which reads its file's stamp, DamagedDatabase, "
            + "which reads a file's schema before it empties the file, and CorpusFolderSweep, which reads a file's "
            + "schema stamp before it deletes an index or a vector cache in a corpus's folder; the schema is CREATE statements only, since an index "
            + "is rebuilt, never migrated. Adding or removing a repository is a deliberate edit of this number, not a silent drift");
    }

    /// <summary>
    /// Domain depends on nothing, and Microsoft.Data.Sqlite is a storage
    /// concern: a row record is a pure record and the reader that fills it
    /// lives in Storage, so no file under src/Domain may name the driver.
    /// </summary>
    [Fact]
    public void Sqlite_NeverAppearsUnderSrcDomain()
    {
        string[] forbidden = { "Microsoft.Data.Sqlite", "SqliteDataReader" };
        var offenders = new List<string>();

        foreach (var file in SourceTree.InLayer("Domain"))
        {
            foreach (var token in forbidden)
            {
                if (file.Text.Contains(token, StringComparison.Ordinal))
                    offenders.Add($"{file.Relative}: {token}");
            }
        }

        offenders.Should().BeEmpty("Domain depends on nothing; the row readers live in Storage:\n" + string.Join("\n", offenders));

        // The rule is only meaningful while Storage does hold the readers.
        SourceTree.Named("Storage/RowReaders.cs").Text.Should().Contain("SqliteDataReader",
            "src/Storage/RowReaders.cs maps a SQLite row onto a Domain record");
    }

    /// <summary>
    /// Domain holds no JSON. A source's metadata and warnings, which are kept
    /// as JSON text, are written in Ingestion and read in Application, and
    /// nothing under src/Domain may name System.Text.Json: not by a using, not
    /// by a qualified name, not by one of its types.
    /// </summary>
    [Fact]
    public void Json_NeverAppearsUnderSrcDomain()
    {
        var offenders = SourceTree.InLayer("Domain").SelectMany(JsonNamedIn).ToList();

        offenders.Should().BeEmpty("Domain depends on nothing, and JSON is read and written above it:\n" + string.Join("\n", offenders));

        // The detector really does detect: a planted file names JSON all three ways.
        const string planted = """
            using System.Text.Json.Nodes;
            internal sealed record R(JsonObject Data) { object M() => System.Text.Json.JsonSerializer.Serialize(1); }
            """;
        JsonNamedIn(new SourceFile("Domain/Planted.cs", "Domain/Planted.cs", planted,
                (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(planted).GetRoot()))
            .Should().Equal("Domain/Planted.cs:1: using System.Text.Json.Nodes", "Domain/Planted.cs:2: names JsonObject",
                "Domain/Planted.cs:2: names JsonSerializer", "Domain/Planted.cs:2: names System.Text.Json.JsonSerializer.Serialize");
    }

    /// <summary>
    /// The standard parsers belong to the formats: AngleSharp, Markdig, YamlDotNet and Tomlyn
    /// are named under src/Ingestion/Formats and nowhere else, so what a text doclens did not
    /// write becomes, and every bound on what the parsers are given, is decided in one folder.
    /// The scan reads compiled code: a using, a written type, a qualified name and a
    /// <c>var</c> each count.
    /// </summary>
    [Fact]
    public void TheStandardParsers_AreNamedOnlyUnderIngestionFormats()
    {
        var compilation = SourceSemantics.Src;
        var outside = SourceTree.Files.Where(f => !f.Relative.StartsWith("Ingestion/Formats/", StringComparison.Ordinal))
            .SelectMany(f => ParsersNamedIn(compilation, f)).ToList();
        var inside = SourceTree.Files.Where(f => f.Relative.StartsWith("Ingestion/Formats/", StringComparison.Ordinal))
            .SelectMany(f => ParsersNamedIn(compilation, f)).ToList();

        outside.Should().BeEmpty("only a format reads a text with a parser:\n" + string.Join("\n", outside));
        inside.Should().Contain(o => o.Contains("using AngleSharp", StringComparison.Ordinal))
            .And.Contain(o => o.Contains("using Markdig", StringComparison.Ordinal))
            .And.Contain(o => o.Contains("using YamlDotNet", StringComparison.Ordinal))
            .And.Contain(o => o.Contains("using Tomlyn", StringComparison.Ordinal), "the rule is only meaningful while the formats use all four");

        // The detector detects: a planted file outside the folder names a parser by a qualified name and through a var.
        var (planted, file) = SourceSemantics.SrcWith("Application/Planted.cs",
            "namespace DocLensMcp.Application;\ninternal static class Planted\n{\n    internal static int M(string text)\n    {\n"
            + "        var tree = Markdig.Markdown.Parse(text);\n        var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(text);\n"
            + "        return tree.Count + page.ChildNodes.Length;\n    }\n}\n");
        ParsersNamedIn(planted, file).Should().Contain(o => o.StartsWith("Application/Planted.cs:6:", StringComparison.Ordinal))
            .And.Contain(o => o.StartsWith("Application/Planted.cs:7:", StringComparison.Ordinal))
            .And.Contain(o => o.StartsWith("Application/Planted.cs:8:", StringComparison.Ordinal));
    }

    /// <summary>
    /// llama.cpp belongs to the providers: LLamaSharp is named under src/Providers and nowhere else, so how a model
    /// is loaded, what it is given and how its native library logs are decided in one folder. The scan reads
    /// compiled code, as the parsers' rule does.
    /// </summary>
    [Fact]
    public void LlamaSharp_IsNamedOnlyUnderProviders()
    {
        var compilation = SourceSemantics.Src;
        var outside = SourceTree.Files.Where(f => f.Layer != "Providers").SelectMany(f => NamedIn(compilation, f, _llamaAssemblies)).ToList();
        var inside = SourceTree.InLayer("Providers").SelectMany(f => NamedIn(compilation, f, _llamaAssemblies)).ToList();

        outside.Should().BeEmpty("only a provider talks to llama.cpp:\n" + string.Join("\n", outside));
        inside.Should().Contain(o => o.Contains("using LLama", StringComparison.Ordinal), "the rule is only meaningful while the providers use it");

        // The detector detects: a planted file outside the folder names LLamaSharp through a qualified name and a var.
        var (planted, file) = SourceSemantics.SrcWith("Application/Planted.cs",
            "namespace DocLensMcp.Application;\ninternal static class Planted\n{\n    internal static int M()\n    {\n"
            + "        var level = LLama.Native.LLamaLogLevel.Error;\n        return (int)level;\n    }\n}\n");
        NamedIn(planted, file, _llamaAssemblies).Should().Contain("Application/Planted.cs:6: var")
            .And.Contain("Application/Planted.cs:6: LLama.Native.LLamaLogLevel.Error");
    }

    private static readonly HashSet<string> _parserAssemblies = new(StringComparer.Ordinal) { "AngleSharp", "Markdig", "YamlDotNet", "Tomlyn" };

    private static readonly HashSet<string> _llamaAssemblies = new(StringComparer.Ordinal) { "LLamaSharp" };

    private static IEnumerable<string> ParsersNamedIn(CSharpCompilation compilation, SourceFile file) => NamedIn(compilation, file, _parserAssemblies);

    /// <summary>
    /// Every line of a file that names a namespace of one of <paramref name="assemblies"/> (LLamaSharp's is LLama) or
    /// binds to a symbol or a type one of them declares.
    /// </summary>
    private static IEnumerable<string> NamedIn(CSharpCompilation compilation, SourceFile file, HashSet<string> assemblies)
    {
        var namespaces = assemblies.Select(a => a == "LLamaSharp" ? "LLama" : a).ToList();
        foreach (var directive in file.Nodes<UsingDirectiveSyntax>())
        {
            if (directive.Name?.ToString() is { } name && namespaces.Any(a => name == a || name.StartsWith(a + ".", StringComparison.Ordinal)))
                yield return $"{file.Where(directive)}: using {name}";
        }
        var model = compilation.GetSemanticModel(file.Root.SyntaxTree);
        foreach (var node in file.Root.DescendantNodes().Where(n => n is ExpressionSyntax or TypeSyntax))
        {
            var assembly = model.GetSymbolInfo(node).Symbol?.ContainingAssembly ?? model.GetTypeInfo(node).Type?.ContainingAssembly;
            if (assembly != null && assemblies.Contains(assembly.Name))
                yield return $"{file.Where(node)}: {node}";
        }
    }

    private static readonly HashSet<string> _jsonTypeNames = new(StringComparer.Ordinal)
    {
        "JsonNode", "JsonObject", "JsonArray", "JsonValue", "JsonElement", "JsonDocument", "JsonProperty",
        "JsonSerializer", "JsonSerializerOptions", "JsonException", "Utf8JsonReader", "Utf8JsonWriter"
    };

    /// <summary>Every place a file names System.Text.Json: a using, a written type name, a qualified name.</summary>
    private static IEnumerable<string> JsonNamedIn(SourceFile file) =>
        file.Nodes<UsingDirectiveSyntax>().Where(u => u.Name?.ToString().StartsWith("System.Text.Json", StringComparison.Ordinal) == true)
            .Select(u => $"{file.Where(u)}: using {u.Name}")
            .Concat(file.Nodes<IdentifierNameSyntax>().Where(n => _jsonTypeNames.Contains(n.Identifier.ValueText))
                .Select(n => $"{file.Where(n)}: names {n.Identifier.ValueText}"))
            .Concat(file.Nodes<MemberAccessExpressionSyntax>()
                .Where(m => m.Parent is not MemberAccessExpressionSyntax && m.ToString().StartsWith("System.Text.Json", StringComparison.Ordinal))
                .Select(m => $"{file.Where(m)}: names {m}"))
            .Distinct();

    /// <summary>
    /// One responsibility per class, measured the only way a test can: a file
    /// that runs past 300 lines is doing more than one thing. The rule covers
    /// every layer and the two root files as well — the composition root is
    /// exempt from the dependency matrix, not from the size of one file. An
    /// exception must be listed here with the reason it earns one; the list is
    /// deliberately empty.
    /// </summary>
    [Fact]
    public void NoSourceFile_RunsPastThreeHundredLines()
    {
        // file name -> why this one file may exceed the limit.
        var allowed = new Dictionary<string, string>(StringComparer.Ordinal);

        var oversized = SourceTree.Files
            .Select(f => (f.Name, Lines: File.ReadAllLines(f.Path).Length))
            .Where(f => f.Lines > 300 && !allowed.ContainsKey(f.Name))
            .Select(f => $"{f.Name}: {f.Lines} lines")
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

        oversized.Should().BeEmpty("one responsibility per class, in every layer:\n" + string.Join("\n", oversized));
        allowed.Should().BeEmpty("an exception to the line limit is a debt, not a convention");
    }

    /// <summary>
    /// Protocol is held tighter than the rest: transport, envelope, era and
    /// dispatch are separate collaborators, so no file there reaches 250 lines.
    /// </summary>
    [Fact]
    public void NoProtocolFile_RunsPastTwoHundredAndFiftyLines()
    {
        var oversized = SourceTree.InLayer("Protocol")
            .Select(f => (f.Name, Lines: File.ReadAllLines(f.Path).Length))
            .Where(f => f.Lines > 250)
            .Select(f => $"{f.Name}: {f.Lines} lines")
            .ToList();

        oversized.Should().BeEmpty("the protocol layer splits by concern:\n" + string.Join("\n", oversized));

        // The rule only means something while the collaborators actually exist.
        SourceTree.InLayer("Protocol").Select(f => f.Name).Should().Contain(
            new[] { "McpServer.cs", "StdioTransport.cs", "JsonRpcEnvelope.cs", "JsonRpcResponses.cs",
                "SessionNegotiator.cs", "ToolCallDispatcher.cs", "StderrLog.cs" });
    }

    /// <summary>
    /// doclens ships as an executable, not a library: nothing outside the
    /// assembly consumes a type, and the test project sees everything through
    /// InternalsVisibleTo. A public type here would be an API promise nobody
    /// asked for, so there are none.
    /// </summary>
    [Fact]
    public void NoTypeUnderSrc_IsDeclaredPublic()
    {
        var published = new List<string>();
        foreach (var file in SourceTree.Files)
        {
            // Top-level declarations only; a public member of an internal
            // type is idiomatic and says nothing about the assembly surface.
            foreach (var type in file.Types.Where(t => t.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax))
            {
                if (type.Modifiers.Any(SyntaxKind.PublicKeyword))
                    published.Add($"{file.Where(type)}: {type.Identifier.ValueText}");
            }
        }

        published.Should().BeEmpty(
            "every type is internal and the test project reads them through InternalsVisibleTo:\n" + string.Join("\n", published));
    }

    /// <summary>
    /// Every reference type under src/ is sealed. Nothing here is
    /// designed to be derived from, so an open class is an invitation nobody
    /// meant to send. Structs (including record structs) are sealed by the
    /// language, interfaces and enums cannot be sealed, and an abstract or
    /// static class is the stated exception. The scan reads the declaration's
    /// modifier list, so it covers nested types and is unmoved by an attribute
    /// or an XML comment sitting in front of the modifiers.
    /// </summary>
    [Fact]
    public void EveryClassUnderSrc_IsSealedAbstractOrStatic()
    {
        var open = new List<string>();
        var abstractOrStatic = new List<string>();
        var sealedTypes = new List<string>();

        foreach (var file in SourceTree.Files)
        {
            foreach (var type in file.ReferenceTypes)
            {
                var where = $"{file.Relative}: {type.Identifier.ValueText}";
                if (type.Modifiers.Any(SyntaxKind.AbstractKeyword) || type.Modifiers.Any(SyntaxKind.StaticKeyword))
                    abstractOrStatic.Add(where);
                else if (type.Modifiers.Any(SyntaxKind.SealedKeyword))
                    sealedTypes.Add(where);
                else
                    open.Add(where);
            }
        }

        open.Should().BeEmpty(
            "every class and record under src/ is sealed unless it is "
            + "abstract or static. Nothing in doclens is an extension point:\n" + string.Join("\n", open));

        // The scan is only meaningful while it really reaches the types.
        sealedTypes.Should().Contain("Application/CompletenessPolicy.cs: CompletenessPolicy");
        sealedTypes.Should().Contain("Ingestion/Formats/CommonMarkTree.cs: DepthGuard", "nested types are scanned too");
        abstractOrStatic.Should().Contain("Tools/ToolOperation.cs: ToolOperation",
            "the one abstract class is the shared tool base");
    }

    /// <summary>
    /// The rules read what the build compiles: no file under <c>src</c> compiles code only
    /// under a preprocessor symbol, so a rule that parses the source with no symbols and a
    /// build that defines <c>DEBUG</c> or <c>RELEASE</c> never read different code. The
    /// directives that choose code (<c>#if</c>, <c>#elif</c>, <c>#else</c>, <c>#define</c>,
    /// <c>#undef</c>) are refused, proved against a planted <c>#if DEBUG</c>; one that chooses
    /// no code, such as <c>#pragma</c>, <c>#nullable</c> or <c>#region</c>, is not.
    /// </summary>
    [Fact]
    public void NothingUnderSrc_IsCompiledOnlyUnderASymbol()
    {
        var found = SourceTree.Files.SelectMany(CodeChoosingDirectives).ToList();
        found.Should().BeEmpty("the rules and the build read one source:\n" + string.Join("\n", found));

        const string Planted = """
            namespace DocLensMcp.Storage;
            internal static class Planted
            {
            #region the planted member
            #pragma warning disable CS0219
            #nullable enable
            #if DEBUG
                public static string Where => "debug";
            #elif TRACE
                public static string Where => "trace";
            #else
                public static string Where => "release";
            #endif
            #endregion
            }
            """;
        var file = new SourceFile("Storage/Planted.cs", "Storage/Planted.cs", Planted,
            (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(Planted).GetRoot());
        CodeChoosingDirectives(file).Select(d => d[(d.IndexOf(": ", StringComparison.Ordinal) + 2)..])
            .Should().Equal("#if DEBUG", "#elif TRACE", "#else");
    }

    // ---- helpers ------------------------------------------------------------

    /// <summary>Every directive in a file that chooses which code is compiled.</summary>
    private static IEnumerable<string> CodeChoosingDirectives(SourceFile file) =>
        file.Root.DescendantTrivia(descendIntoTrivia: true)
            .Where(t => t.IsKind(SyntaxKind.IfDirectiveTrivia) || t.IsKind(SyntaxKind.ElifDirectiveTrivia) || t.IsKind(SyntaxKind.ElseDirectiveTrivia)
                        || t.IsKind(SyntaxKind.DefineDirectiveTrivia) || t.IsKind(SyntaxKind.UndefDirectiveTrivia))
            .Select(t => $"{file.Relative}:{file.Root.SyntaxTree.GetLineSpan(t.Span).StartLinePosition.Line + 1}: {t.ToString().Trim()}");

    /// <summary>
    /// The layer a type name belongs to, or null for a name no layer declares.
    /// The SQLite driver's own types are Storage's however they are spelled and
    /// whoever declares them, which is the one answer the declaration map
    /// cannot give: the driver is a package, not a folder under src/.
    /// </summary>
    private static string? OwnerOf(string typeName, Dictionary<string, string> owners) =>
        _storageDriverTypes.Contains(typeName, StringComparer.Ordinal) ? "Storage" : owners.GetValueOrDefault(typeName);

    /// <summary>
    /// The layer a dotted namespace belongs to, or null: <c>DocLensMcp.Storage</c>
    /// is Storage's and so is <c>Microsoft.Data.Sqlite</c>, which is the driver
    /// Storage exists to keep to itself.
    /// </summary>
    private static string? LayerOfNamespace(string dotted)
    {
        if (dotted.StartsWith(StorageDriverNamespace, StringComparison.Ordinal))
            return "Storage";
        if (!dotted.StartsWith("DocLensMcp.", StringComparison.Ordinal))
            return null;
        var layer = dotted["DocLensMcp.".Length..].Split('.')[0];
        return _allowed.ContainsKey(layer) ? layer : null;
    }

    private static readonly string[] _sqlKeywords =
        { "SELECT", "INSERT", "UPDATE", "DELETE", "CREATE", "DROP", "ALTER", "PRAGMA", "WITH" };

    /// <summary>Every SQL keyword that appears as a whole word in one of a file's compile-time strings.</summary>
    private static HashSet<string> SqlKeywordsIn(SourceFile file)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (value, _) in Syntactic.StringConstants(file))
        {
            foreach (var keyword in _sqlKeywords)
            {
                if (Regex.IsMatch(value, $@"\b{keyword}\b"))
                    found.Add(keyword);
            }
        }
        return found;
    }

    /// <summary>
    /// Every type declared under src/, mapped to the layer that owns it. The
    /// map answers "which layer is this name from?", so it holds the names a
    /// layer publishes: top-level declarations. A nested or file-private type
    /// is not part of a layer's surface and its name may repeat as an ordinary
    /// member name elsewhere, which is why the duplicate scan above is wider
    /// than this one.
    /// </summary>
    private static Dictionary<string, string> TypesByName()
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in SourceTree.Files.Where(f => f.Layer.Length > 0))
        {
            foreach (var type in file.Types.Where(t => t.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax))
            {
                owners.TryAdd(type.Identifier.ValueText, file.Layer);
            }
        }
        return owners;
    }

    /// <summary>
    /// Every type declared under src/ — nested ones too — mapped to every
    /// "Layer/File.cs:line" that declares it. A name with two entries is a
    /// duplicate, which is the whole point: collecting all of them is what
    /// lets the test above see one.
    /// </summary>
    private static Dictionary<string, List<string>> DeclarationsByName()
    {
        var declarations = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var file in SourceTree.Files.Where(f => f.Layer.Length > 0))
        {
            foreach (var type in file.Types)
            {
                var name = type.Identifier.ValueText;
                if (!declarations.TryGetValue(name, out var sites))
                    declarations[name] = sites = new List<string>();
                sites.Add(file.Where(type));
            }
        }
        return declarations;
    }
}
