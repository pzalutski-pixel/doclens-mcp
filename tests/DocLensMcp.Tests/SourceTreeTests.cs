using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DocLensMcp.Tests;

/// <summary>
/// The resolvers the structural tests are built on, driven against planted source. A structural test
/// is only as good as what its resolver sees, and ordinary C# can hide what a rule looks for: a SQL
/// keyword assembled into a <c>const string</c> field and read by name, or a <c>ResponseMetadata</c>
/// built as a target-typed <c>new()</c> passed straight to a method. Each case is planted so the
/// resolver is proven on the evasion itself, not on the sources happening not to contain one.
/// </summary>
public sealed class SourceTreeTests
{
    /// <summary>
    /// A file of planted source, parsed the way SourceTree parses a real one.
    /// <paramref name="header"/> is whatever belongs above the namespace — the
    /// using directives, when a case is about one.
    /// </summary>
    private static SourceFile Planted(string body, string header = "")
    {
        var text = header + "namespace DocLensMcp.Tools;\n\ninternal sealed class Planted\n{\n" + body + "\n}\n";
        var tree = CSharpSyntaxTree.ParseText(text,
            new CSharpParseOptions(LanguageVersion.Preview, DocumentationMode.None));
        tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
            .Should().BeEmpty("the planted source must parse, or it proves nothing");
        return new SourceFile("planted.cs", "Tools/Planted.cs", text, (CompilationUnitSyntax)tree.GetRoot());
    }

    // ---- const string fields fold into the string scan ----------------------

    /// <summary>
    /// No file outside Storage holds SQL: the scan reads every compile-time string there and fails on a
    /// word-bounded upper-case SQL keyword. A keyword split across a <c>+</c> chain reads as the word it
    /// becomes, even when the chain is moved into a <c>const string</c> field and used by name.
    /// </summary>
    [Fact]
    public void AKeywordAssembledIntoAConstField_IsReadAsTheWordItBecomes()
    {
        var file = Planted(
            "    private const string Verb = \"SEL\" + \"ECT\";\n"
            + "    private string Query() => Verb + \" title FROM sources\";\n");

        var constants = Syntactic.StringConstants(file).Select(c => c.Value).ToList();

        constants.Should().Contain("SELECT title FROM sources",
            "the field's value is a compile-time string, and so is the sum it is part of");
    }

    [Fact]
    public void AConstFieldReadThroughItsTypeName_FoldsTheSameWay()
    {
        var file = Planted(
            "    internal const string Verb = \"DEL\" + \"ETE\";\n"
            + "    private string Query() => Planted.Verb + \" FROM units\";\n");

        Syntactic.StringConstants(file).Select(c => c.Value).Should().Contain("DELETE FROM units");
    }

    [Fact]
    public void AFieldThatIsNotConst_IsNotFolded()
    {
        var file = Planted(
            "    private static readonly string Verb = \"SEL\" + \"ECT\";\n"
            + "    private string Query() => Verb + \" 1\";\n");

        Syntactic.StringConstants(file).Select(c => c.Value).Should().NotContain("SELECT 1",
            "a readonly field is assigned at run time; folding it would be a guess, and the scan does not guess");
        Syntactic.ConstantString(SyntaxFactory.ParseExpression("Verb"), file).Should().BeNull();
    }

    [Fact]
    public void AConstantFromAnotherFile_IsStillHonestlyUnknown()
    {
        var file = Planted("    private string Query() => Elsewhere.Verb + \" 1\";\n");

        Syntactic.ConstantString(SyntaxFactory.ParseExpression("Elsewhere.Verb"), file).Should().BeNull(
            "the fold is file-local and syntactic; there is no semantic model here");
    }

    // ---- a target-typed new() handed to a method ----------------------------

    /// <summary>
    /// A tool never constructs a <c>ResponseMetadata</c>. The scan resolves a target-typed <c>new()</c>
    /// through the declaration that wrote its type down: a variable, a field, a return. Passed straight
    /// to a method, nothing at the call site writes it, so the scan reads the parameter type off the
    /// method's declaration by argument position rather than refusing to guess.
    /// </summary>
    [Fact]
    public void ATargetTypedNewPassedToAMethod_ResolvesToThatParametersType()
    {
        var file = Planted("    private ToolResult Answer(object data) => ToolResult.Ok(data, new(), \"map\");\n");

        var created = file.Nodes<BaseObjectCreationExpressionSyntax>().Select(Syntactic.CreatedTypeName).ToList();

        created.Should().Equal(new[] { "ResponseMetadata" },
            "ToolResult.Ok's second parameter is a ResponseMetadata, so that is what the new() builds");
    }

    [Fact]
    public void ATargetTypedNewInAnotherPosition_ResolvesToThatPositionsType()
    {
        var file = Planted("    private ToolResult Answer(ResponseMetadata meta) => ToolResult.Fail(\"CODE\", new());\n");

        file.Nodes<BaseObjectCreationExpressionSyntax>().Select(Syntactic.CreatedTypeName)
            .Should().Equal(new[] { "string" }, "Fail's second parameter is the message, not the block");
    }

    [Fact]
    public void ANewForAMethodNobodyDeclares_IsStillUnresolved()
    {
        var file = Planted("    private void Answer() => SomethingNobodyDeclaresAnywhere(new());\n");

        file.Nodes<BaseObjectCreationExpressionSyntax>().Select(Syntactic.CreatedTypeName)
            .Should().Equal(new string?[] { null }, "an unknown name resolves to nothing rather than to a guess");
    }

    // ---- a target-typed new() inside a lambda --------------------------------

    /// <summary>
    /// A lambda is a factory written inline, and the type it produces is the last type argument of the
    /// delegate the variable is declared with. Otherwise
    /// <c>Func&lt;ICorpusContextProvider, SearchService&gt; f = c =&gt; new(c);</c>
    /// in a tool would construct an Application type no scan could see.
    /// </summary>
    [Fact]
    public void ATargetTypedNewInsideALambda_ResolvesToTheDelegatesResultType()
    {
        var file = Planted(
            "    private static readonly Func<ICorpusContextProvider, SearchService> F = c => new(c);\n");

        file.Nodes<BaseObjectCreationExpressionSyntax>().Select(Syntactic.CreatedTypeName)
            .Should().Equal(new[] { "SearchService" },
                "Func<…, T>'s last type argument is what the lambda hands back, so that is what the new() builds");
    }

    [Fact]
    public void ATargetTypedNewInsideAnAnonymousMethod_ResolvesTheSameWay()
    {
        var file = Planted(
            "    private static readonly Func<CorpusMap> F = delegate { return new(); };\n");

        file.Nodes<BaseObjectCreationExpressionSyntax>().Select(Syntactic.CreatedTypeName)
            .Should().Equal(new[] { "CorpusMap" }, "a delegate body is a lambda body written the old way");
    }

    [Fact]
    public void ALambdaWhoseDelegateTypeNobodyWritesDown_IsStillHonestlyUnknown()
    {
        var file = Planted("    private static object Make() => Register(c => new());\n");

        file.Nodes<BaseObjectCreationExpressionSyntax>().Select(Syntactic.CreatedTypeName)
            .Should().Equal(new string?[] { null },
                "nothing writes the delegate's type down, and the scan refuses to guess rather than name a type");
    }

    // ---- an alias standing in for a type the layer may not name -------------

    /// <summary>
    /// A <c>using</c> alias names a type once, in a directive, and every later use is spelled with the
    /// alias, which no scan of written names can attribute. Unless the directive is resolved,
    /// <c>using Alias = Microsoft.Data.Sqlite.SqliteTransaction;</c> in a tool, with <c>Alias</c> as a
    /// parameter type, walks past the dependency rule.
    /// </summary>
    [Fact]
    public void AUsingAlias_IsResolvedToTheTypeItStandsFor()
    {
        var file = Planted("    private static bool IsOpen(Alias? transaction) => transaction != null;\n",
            "using Alias = Microsoft.Data.Sqlite.SqliteTransaction;\n\n");

        var aliases = Syntactic.UsingAliases(file);

        aliases.Should().Equal(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Alias"] = "Microsoft.Data.Sqlite.SqliteTransaction"
        });
        Syntactic.AliasedTypeName(aliases["Alias"]).Should().Be("SqliteTransaction",
            "the alias is a second name for the driver's transaction, and it is read as that type");
    }

    [Fact]
    public void AnAliasToAGenericType_IsReadAsThatType()
    {
        var file = Planted("    private static Rows? Empty() => null;\n",
            "using Rows = System.Collections.Generic.List<Microsoft.Data.Sqlite.SqliteDataReader>;\n\n");

        Syntactic.AliasedTypeName(Syntactic.UsingAliases(file)["Rows"]).Should().Be("List");
    }

    [Fact]
    public void APlainImport_IsNotAnAlias()
    {
        var file = Planted("    private static int One() => 1;\n", "using DocLensMcp.Application;\n\n");

        Syntactic.UsingAliases(file).Should().BeEmpty("an import brings names into scope; it does not rename one");
    }
}
