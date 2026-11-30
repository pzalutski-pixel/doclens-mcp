using System.Collections.Immutable;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace DocLensMcp.Tests;

/// <summary>
/// The architecture rules other than dependency direction, enforced over the sources under src/.
/// They read the parsed <see cref="SourceTree"/>, not file text: a field with no access modifier,
/// a base list wrapped onto the next line and a target-typed <c>new()</c> are ordinary C# that a
/// regex over the text would miss.
/// </summary>
public partial class ArchitectureRuleTests
{
    /// <summary>
    /// Every answer an operation gives goes through <c>ToolOperation.Answer</c>, which builds it from
    /// its data, the completeness block the policy gave and the tools to call next. An operation that
    /// called <c>ToolResult.Ok</c> itself would be a second place an answer is shaped; the scan is
    /// proved against a planted operation that does.
    /// </summary>
    [Fact]
    public void EveryOperation_AnswersThroughTheOneAnswer()
    {
        static IEnumerable<string> Direct(SourceFile file) =>
            file.Nodes<InvocationExpressionSyntax>()
                .Where(call => call.Expression is MemberAccessExpressionSyntax
                { Name.Identifier.ValueText: "Ok", Expression: IdentifierNameSyntax { Identifier.ValueText: "ToolResult" } })
                .Select(call => file.Where(call));

        var offenders = SourceTree.InLayer("Tools").Where(f => f.Name != "ToolOperation.cs").SelectMany(Direct).ToList();
        offenders.Should().BeEmpty("an operation answers through ToolOperation.Answer:\n" + string.Join("\n", offenders));
        Direct(SourceTree.Named("Tools/ToolOperation.cs")).Should().ContainSingle("the one answer is built there");
        SourceTree.InLayer("Tools").Sum(f => f.Nodes<InvocationExpressionSyntax>()
                .Count(c => c.Expression is IdentifierNameSyntax { Identifier.ValueText: "Answer" }))
            .Should().BeGreaterThanOrEqualTo(5, "each of the five operations answers through it");
        Direct(Planted("Tools/PlantedOperation.cs", "class O { object M() => ToolResult.Ok(data, meta, \"map\"); }"))
            .Should().ContainSingle("a planted operation that answers itself is found");
    }

    /// <summary>
    /// The completeness block is built in one place. A tool asks <c>CompletenessPolicy</c> and
    /// publishes what it gets: it never constructs a <c>ResponseMetadata</c>, written out or
    /// target-typed, and never removes a reason the policy stated. It may only append its own
    /// reason with <c>&lt;meta&gt; with { Reasons = &lt;meta&gt;.Reasons.Concat(…).ToArray() }</c>,
    /// which can add to what the policy decided but never subtract from it. No tool appends
    /// either: each publishes the block exactly as the policy gave it.
    /// </summary>
    [Fact]
    public void NoToolConstructsOrEditsItsOwnCompletenessBlock()
    {
        var offenders = new List<string>();

        // Anywhere under src/: exactly one file may build the block.
        var builders = new List<string>();
        foreach (var file in SourceTree.Files)
        {
            foreach (var creation in file.Nodes<BaseObjectCreationExpressionSyntax>())
            {
                if (Syntactic.CreatedTypeName(creation) != nameof(ResponseMetadata))
                    continue;
                builders.Add(file.Relative);
                if (file.Name != "CompletenessPolicy.cs")
                    offenders.Add($"{file.Where(creation)}: constructs a ResponseMetadata; ask CompletenessPolicy for one");
            }
        }

        foreach (var file in SourceTree.InLayer("Tools"))
        {
            // Filtering the policy's reasons: `<something>.Reasons.Where(...)`.
            foreach (var call in file.Nodes<InvocationExpressionSyntax>())
            {
                if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Where" } where
                    && where.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Reasons" })
                {
                    offenders.Add($"{file.Where(call)}: filters the policy's reasons; "
                        + "the policy must not state the reason in the first place");
                }
            }

            // Any other assignment to Reasons — in an object initializer, in a
            // `with`, or to the property directly — unless it is the append.
            foreach (var assignment in file.Nodes<AssignmentExpressionSyntax>())
            {
                if (AssignedName(assignment.Left) != "Reasons")
                    continue;
                if (IsSanctionedAppend(assignment))
                    continue;
                offenders.Add($"{file.Where(assignment)}: assigns Reasons outside the sanctioned "
                    + "`with { Reasons = <policy meta>.Reasons.Concat(...).ToArray() }` append");
            }
        }

        offenders.Should().BeEmpty(
            "CompletenessPolicy is the only place that builds the answer contract. "
            + "The one pattern a tool may use is appending its own reason to the policy's:\n"
            + "    meta with { Reasons = meta.Reasons.Concat(new[] { extra }).ToArray() }\n"
            + "Constructing a ResponseMetadata, or dropping a reason the policy stated, is the violation:\n"
            + string.Join("\n", offenders));

        // The rule is only meaningful while the policy really is the sole builder.
        builders.Distinct().Should().Equal(new[] { "Application/CompletenessPolicy.cs" },
            "exactly one file under src/ may construct the completeness block");
        builders.Should().HaveCount(2, "CompletenessPolicy builds the block in Build() and in NoCorpusLoaded()");

        // And while no tool edits the block at all: each publishes the policy's block as it is given.
        var withs = SourceTree.InLayer("Tools").SelectMany(f => f.Nodes<WithExpressionSyntax>()).ToList();
        withs.Should().BeEmpty("no tool narrows or appends to the block the policy builds; one that does is a "
            + "deliberate edit of this check");
    }

    /// <summary>
    /// One tool, one class, one file, and the registry publishes each of them
    /// exactly once. A class is a tool when its base list names
    /// <c>ToolOperation</c> or <c>IToolOperation</c>, however that base list is
    /// wrapped across lines; the abstract base itself is not a tool.
    /// </summary>
    [Fact]
    public void EveryToolIsOneClassInOneFile_AndTheRegistryListsItOnce()
    {
        var byFile = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var file in SourceTree.InLayer("Tools"))
        {
            var found = file.Nodes<ClassDeclarationSyntax>()
                .Where(type => !type.Modifiers.Any(SyntaxKind.AbstractKeyword))
                .Where(type => type.BaseList?.Types
                    .Select(b => Syntactic.SimpleName(b.Type))
                    .Any(name => name is "ToolOperation" or "IToolOperation") == true)
                .Select(type => type.Identifier.ValueText)
                .ToList();
            if (found.Count > 0)
                byFile[file.Name] = found;
        }

        var crowded = byFile.Where(f => f.Value.Count > 1)
            .Select(f => $"{f.Key}: {string.Join(", ", f.Value)}").ToList();
        crowded.Should().BeEmpty("one tool, one class, one file:\n" + string.Join("\n", crowded));

        var operationFiles = byFile.Keys.OrderBy(f => f, StringComparer.Ordinal).ToList();
        operationFiles.Should().HaveCount(5, "five tools, five files:\n" + string.Join("\n", operationFiles));

        var published = TestRegistry.Definitions.Select(d => d.Name).ToList();
        published.Should().HaveCount(5).And.OnlyHaveUniqueItems("a tool is published exactly once");
        published.Should().Equal("map", "search", "load_corpus", "get", "health_check");

        // The class names and the published names must line up one for one.
        var classes = byFile.Values.SelectMany(v => v).ToList();
        classes.Should().HaveCount(5).And.OnlyHaveUniqueItems();

        // The composition root is the registry's source: every operation class is built there exactly once.
        var listed = SourceTree.Named("Composition.cs").Nodes<ObjectCreationExpressionSyntax>()
            .Select(creation => Syntactic.SimpleName(creation.Type))
            .Where(name => name != null && classes.Contains(name!, StringComparer.Ordinal))
            .ToList();
        listed.Should().OnlyHaveUniqueItems("the composition root builds a tool once");
        listed.Should().BeEquivalentTo(classes, "the composition root builds every operation class and no other");
    }

    /// <summary>
    /// Typed contracts on the wire: an answer is a record in Contracts, so an
    /// anonymous object never crosses a layer boundary. The scan covers
    /// every <c>new { … }</c> under src/, with exactly two exceptions:
    ///
    /// <list type="bullet">
    /// <item>the JSON-Schema literal inside a tool's published
    /// <c>ToolDefinition</c> initializer — a schema document, not an answer.
    /// It must be part of the document: a <c>new { }</c> inside a lambda in
    /// that initializer is code that runs, not schema, and is a violation.</item>
    /// <item><c>src/Protocol/JsonRpcResponses.cs</c> and
    /// <c>src/Protocol/SessionNegotiator.cs</c>, which write the JSON-RPC
    /// envelope itself. The envelope's member order is the wire order
    /// (jsonrpc, id, then result or error), and it is not a doclens contract
    /// but JSON-RPC 2.0 §5.</item>
    /// </list>
    /// </summary>
    [Fact]
    public void NoAnonymousObject_OutsideAPublishedToolSchema()
    {
        string[] envelopes = { "Protocol/JsonRpcResponses.cs", "Protocol/SessionNegotiator.cs" };
        var offenders = new List<string>();
        var inSchemas = 0;
        var inEnvelopes = 0;

        foreach (var file in SourceTree.Files)
        {
            foreach (var anonymous in file.Nodes<AnonymousObjectCreationExpressionSyntax>())
            {
                if (envelopes.Contains(file.Relative, StringComparer.Ordinal))
                { inEnvelopes++; continue; }
                if (InsideAToolSchema(anonymous))
                { inSchemas++; continue; }
                offenders.Add($"{file.Where(anonymous)}: anonymous object");
            }
        }

        offenders.Should().BeEmpty(
            "every response is a record in Contracts. The only anonymous objects "
            + "src/ may hold are the JSON Schema inside `ToolDefinition Definition { get; } = new(...)` and the "
            + "JSON-RPC envelope in src/Protocol/JsonRpcResponses.cs and src/Protocol/SessionNegotiator.cs:\n"
            + string.Join("\n", offenders));

        // The rule is only meaningful while the schemas really are anonymous objects.
        var schemaProperties = SourceTree.InLayer("Tools")
            .SelectMany(f => f.Nodes<PropertyDeclarationSyntax>())
            .Count(p => Syntactic.SimpleName(p.Type) == nameof(ToolDefinition) && p.Initializer != null);
        schemaProperties.Should().Be(5, "each of the five tools declares its own published schema");
        inSchemas.Should().Be(26, "the five schema documents, counted so the exception cannot quietly widen");
        inEnvelopes.Should().Be(6, "five envelope shapes in JsonRpcResponses (the error body nests inside the error "
            + "envelope) and the era mismatch in SessionNegotiator");
    }

    /// <summary>
    /// The catalog holds the open corpus. An operation is handed what it needs
    /// and keeps nothing of its own, so no field under src/Tools is anything but
    /// <c>const</c> or <c>readonly</c> — whatever its access modifier, and a
    /// field written with none at all (C# defaults it to private) is a field
    /// all the same. No settable property, and therefore no static mutable
    /// cache either.
    /// </summary>
    [Fact]
    public void NoToolOperation_KeepsMutableStateOfItsOwn()
    {
        var offenders = new List<string>();

        foreach (var file in SourceTree.InLayer("Tools"))
        {
            foreach (var field in file.Nodes<FieldDeclarationSyntax>())
            {
                if (field.Modifiers.Any(SyntaxKind.ConstKeyword) || field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword))
                    continue;
                var names = string.Join(", ", field.Declaration.Variables.Select(v => v.Identifier.ValueText));
                var kind = field.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static field" : "field";
                offenders.Add($"{file.Where(field)}: {kind} '{names}' is neither const nor readonly");
            }

            foreach (var property in file.Nodes<PropertyDeclarationSyntax>())
            {
                if (property.AccessorList?.Accessors.Any(a => a.IsKind(SyntaxKind.SetAccessorDeclaration)) == true)
                    offenders.Add($"{file.Where(property)}: property '{property.Identifier.ValueText}' has a setter");
            }
        }

        offenders.Should().BeEmpty(
            "the catalog holds the open corpus; an operation receives what it "
            + "needs and keeps none of its own:\n" + string.Join("\n", offenders));

        // The rule is only meaningful while the shared dependencies really are injected and unreplaceable.
        var policy = SourceTree.Named("Tools/ToolOperation.cs").Nodes<PropertyDeclarationSyntax>()
            .Single(p => p.Identifier.ValueText == "Completeness");
        Syntactic.SimpleName(policy.Type).Should().Be(nameof(CompletenessPolicy));
        policy.Modifiers.Any(SyntaxKind.ProtectedKeyword).Should().BeTrue();
        policy.AccessorList!.Accessors.Select(a => a.Keyword.ValueText).Should().Equal(new[] { "get" },
            "the policy arrives through the base and cannot be replaced");
        SourceTree.Named("Tools/ToolOperation.cs").Nodes<FieldDeclarationSyntax>()
            .Single(f => Syntactic.SimpleName(f.Declaration.Type) == nameof(SyncGate))
            .Modifiers.Any(SyntaxKind.ReadOnlyKeyword).Should().BeTrue("the gate arrives through the base too");
    }

    /// <summary>
    /// An Application type is complete when its constructor returns: no property under
    /// <c>src/Application</c> has a setter anything outside the declaring type can write. A
    /// pipeline set on <c>OpenedCorpus</c> after construction would force the sync gate to
    /// null-check it and throw <c>CorpusNotLoadedException</c> for a corpus that is loaded. The
    /// settable slots that are the layer's own state are locked by name so the list cannot grow quietly.
    /// </summary>
    [Fact]
    public void NoApplicationType_HasASettableProperty()
    {
        // The whole of Application's mutable state, as <Type>.<Property>: which
        // corpus is open, why the startup auto-load left none open, and what
        // the last sync did. Each is written only by the type that declares it.
        string[] slots = { "CorpusContextHolder.AutoLoadProblem", "CorpusContextHolder.Current", "SyncGate.LastSyncReport" };

        var settable = new List<string>();
        var offenders = new List<string>();
        foreach (var file in FilesUnder("Application/"))
        {
            foreach (var (property, name, privateSetter) in SettableProperties(file.Root))
            {
                settable.Add(name);
                if (!privateSetter)
                    offenders.Add($"{file.Where(property)}: {name} has a setter anything can assign");
            }
        }

        offenders.Should().BeEmpty(
            "an Application type is built once and is complete when its "
            + "constructor returns. A property something else assigns afterwards is a second construction "
            + "phase, and the null check it forces on every reader is a lie about what can happen:\n"
            + string.Join("\n", offenders));

        settable.OrderBy(name => name, StringComparer.Ordinal).Should().Equal(slots,
            "these are the slots Application keeps, and a fourth is a deliberate edit of this list");

        // The detector really does detect: the same scan over a public settable
        // pipeline on the open corpus finds it, and reads that anything could write it.
        var planted = CSharpSyntaxTree
            .ParseText("class OpenedCorpus { public IngestionPipeline? Pipeline { get; set; } }").GetRoot();
        SettableProperties(planted).Select(p => (p.Name, p.PrivateSetter))
            .Should().Equal(new[] { ("OpenedCorpus.Pipeline", false) },
                "a two-phase pipeline hung on the open corpus would be found by exactly this scan");
    }

    /// <summary>
    /// A connector decodes its vendor's encoding into a standard content type
    /// and stops there: what a content type then becomes is the format's
    /// business, and a connector that reached into <c>Ingestion/Formats</c>
    /// would be deciding both. The shared machinery is the tag lexer in
    /// <c>Ingestion/Text</c>, which belongs to neither and is named by both.
    /// </summary>
    [Fact]
    public void NoConnector_NamesATypeDeclaredByAFormat()
    {
        var formatTypes = SourceTree.Files
            .Where(f => f.Relative.StartsWith("Ingestion/Formats/", StringComparison.Ordinal))
            .SelectMany(f => f.Types)
            .Select(t => t.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);
        formatTypes.Should().Contain("HtmlFormat", "the scan is only meaningful while the formats declare types");

        var connectorFiles = SourceTree.Files
            .Where(f => f.Relative.StartsWith("Ingestion/Connectors/", StringComparison.Ordinal)).ToList();
        connectorFiles.Should().HaveCountGreaterThanOrEqualTo(3,
            "the scan must actually reach the connectors: the file system's connector, its walk and its glob matcher");

        var offenders = new List<string>();
        foreach (var file in connectorFiles)
        {
            foreach (var name in Names(file.Root))
            {
                if (formatTypes.Contains(name.Identifier.ValueText))
                    offenders.Add($"{file.Where(name)}: names {name.Identifier.ValueText}, which a format declares");
            }
        }

        offenders.Should().BeEmpty(
            "a connector normalizes its vendor's encoding to a standard content type and stops; "
            + "what that type becomes is the format's decision. Shared text machinery belongs in Ingestion/Text:\n"
            + string.Join("\n", offenders));

        // The detector really does detect: the same scan over a planted file finds it.
        var planted = CSharpSyntaxTree.ParseText("class X { void M() { _ = new HtmlFormat(); } }").GetRoot();
        Names(planted).Select(n => n.Identifier.ValueText).Should().Contain("HtmlFormat",
            "a connector that constructed a format would be found by exactly this scan");
    }

    /// <summary>
    /// One composition root: every service, every query, every operation,
    /// the tool set and the server are constructed in
    /// <c>src/Composition.cs</c> and nowhere else, so what doclens is made of is
    /// readable in one file instead of inferred from constructors calling
    /// constructors. The scan reads object creations — written out or
    /// target-typed — of every one of those types under <c>src/</c>.
    /// </summary>
    [Fact]
    public void OnlyTheCompositionRoot_ConstructsServicesAndOperations()
    {
        var composed = ComposedTypeNames();
        composed.Should().Contain(new[] { "CorpusCatalog", "SyncGate", "CompletenessPolicy", "ToolSet", "McpServer" });
        composed.Should().Contain("MapOperation", "the five operations are composed, not new-ed where they are used");
        composed.Should().Contain("SearchService", "the queries are composed too");
        composed.Should().NotContain("SearchOutcome", "an answer record is data a query returns, not a service");

        var offenders = new List<string>();
        foreach (var file in SourceTree.Files.Where(f => f.Relative != "Composition.cs"))
        {
            foreach (var creation in file.Nodes<BaseObjectCreationExpressionSyntax>())
            {
                if (Syntactic.CreatedTypeName(creation) is { } name && composed.Contains(name))
                    offenders.Add($"{file.Where(creation)}: constructs {name}");
            }
        }

        offenders.Should().BeEmpty(
            "src/Composition.cs is the only place that builds a service, a query, "
            + "an operation, the tool set or the server. Everything else receives what it needs:\n"
            + string.Join("\n", offenders));

        // The detector really does detect: the same scan over a planted file finds it.
        var planted = CSharpSyntaxTree.ParseText("class X { object M() => new CorpusCatalog(); }").GetRoot();
        planted.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()
            .Select(Syntactic.CreatedTypeName).Should().Contain("CorpusCatalog",
                "a second place constructing the catalog would be found by exactly this scan");

        // And through a factory written inline, which writes no type down at
        // the `new` at all: the delegate's last type argument is what it builds.
        var viaLambda = CSharpSyntaxTree
            .ParseText("class X { object M() { Func<int, CorpusCatalog> f = i => new(); return f; } }").GetRoot();
        viaLambda.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()
            .Select(Syntactic.CreatedTypeName).Should().Contain("CorpusCatalog",
                "a `Func<…, CorpusCatalog> f = i => new()` builds one, and the scan reads it as one");
    }

    /// <summary>
    /// The read side never writes. No file under <c>src/Application/Queries</c> opens a unit of
    /// work or calls a repository member that writes, because a repository method outside a
    /// transaction still commits on its own: <c>Units.Insert(…)</c> opens no transaction and
    /// adds a row. A member writes when a type under <c>src/Storage</c> declares it and its
    /// name begins with one of the verbs below; a read-only member with such a name is
    /// allow-listed by name, so the exception cannot quietly grow.
    /// </summary>
    [Fact]
    public void NoQuery_WritesTheStore()
    {
        string[] verbs =
        {
            "Insert", "Upsert", "Update", "Delete", "Retire", "Mark",
            "Set", "Touch", "Drop", "Append", "Deactivate", "Revive"
        };
        // Reads whose names begin with a write verb, each named so the exception
        // is a list rather than a rule about what a name might mean.
        string[] readsThatLookLikeWrites = Array.Empty<string>();

        var storageMembers = SourceTree.InLayer("Storage")
            .SelectMany(file => file.Nodes<MethodDeclarationSyntax>().Select(m => m.Identifier.ValueText)
                .Concat(file.Nodes<PropertyDeclarationSyntax>().Select(p => p.Identifier.ValueText)))
            .ToHashSet(StringComparer.Ordinal);
        storageMembers.Should().Contain(new[] { "Insert", "Upsert", "BeginImmediate" },
            "the scan is only meaningful while Storage really declares these");

        bool Writes(string? name) =>
            name != null && storageMembers.Contains(name)
            && verbs.Any(verb => name.StartsWith(verb, StringComparison.Ordinal))
            && !readsThatLookLikeWrites.Contains(name, StringComparer.Ordinal);

        var offenders = new List<string>();
        var allowed = new List<string>();
        foreach (var file in FilesUnder("Application/Queries/"))
        {
            foreach (var call in file.Nodes<InvocationExpressionSyntax>())
            {
                var name = Syntactic.InvokedName(call);
                if (name == "BeginImmediate")
                    offenders.Add($"{file.Where(call)}: opens a transaction");
                else if (Writes(name))
                    offenders.Add($"{file.Where(call)}: calls {name}, which writes the store");
                else if (name != null && readsThatLookLikeWrites.Contains(name, StringComparer.Ordinal))
                    allowed.Add(name);
            }
        }

        offenders.Should().BeEmpty(
            "a query reads; the write side opens the unit of work and makes the change:\n"
            + string.Join("\n", offenders));

        // The allow-list is a list of members that are actually called, not a
        // standing permission: a name nobody calls comes off it.
        allowed.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)
            .Should().Equal(readsThatLookLikeWrites,
                "every read-only member the verb list catches is named here, and each one is really called");

        // The rule is only meaningful while the write side really does both.
        var ingestion = SourceTree.InLayer("Ingestion")
            .SelectMany(f => f.Nodes<InvocationExpressionSyntax>())
            .Select(Syntactic.InvokedName).ToList();
        ingestion.Count(name => name == "BeginImmediate").Should().BeGreaterThan(0,
            "Ingestion is where a transaction is opened");
        ingestion.Count(Writes).Should().BeGreaterThan(0, "Ingestion is where the store is written");

        // The detector really does detect: the same scan over planted source finds both.
        var planted = CSharpSyntaxTree.ParseText(
            "class X { void M() { using var t = Corpus.BeginImmediate(); Corpus.Units.Insert(row); } }").GetRoot();
        var plantedNames = planted.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(Syntactic.InvokedName).ToList();
        plantedNames.Should().Contain("BeginImmediate",
            "a query that opened a transaction would be found by exactly this scan");
        plantedNames.Where(Writes).Should().Equal(new[] { "Insert" },
            "a query that added a section would be found by exactly this scan");
    }

    /// <summary>
    /// An operation receives its collaborators: no file under <c>src/Tools</c> constructs a type
    /// declared under <c>src/Application</c>, because a per-call
    /// <c>new SearchService(corpus)</c> makes a tool's dependencies invisible.
    /// </summary>
    [Fact]
    public void NoOperation_ConstructsAnApplicationType()
    {
        var applicationTypes = TopLevelTypeNamesUnder("Application/");
        applicationTypes.Should().Contain(new[] { "SearchService", "CorpusMap", "CorpusCatalog" },
            "the scan is only meaningful while Application declares these");

        var offenders = new List<string>();
        foreach (var file in SourceTree.InLayer("Tools"))
        {
            foreach (var creation in file.Nodes<BaseObjectCreationExpressionSyntax>())
            {
                if (Syntactic.CreatedTypeName(creation) is { } name && applicationTypes.Contains(name))
                    offenders.Add($"{file.Where(creation)}: constructs {name}");
            }
        }

        offenders.Should().BeEmpty(
            "an operation names its dependencies in its constructor and the composition root supplies them:\n"
            + string.Join("\n", offenders));

        // The detector really does detect: the same scan over a planted file finds it.
        var planted = CSharpSyntaxTree.ParseText("class X { object M() => new SearchService(); }").GetRoot();
        planted.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()
            .Select(Syntactic.CreatedTypeName).Should().Contain("SearchService",
                "a tool building its own query would be found by exactly this scan");

        // Including the form that names no type at the `new`: a per-call factory
        // held in a `Func<…, SearchService>` is the same tool building the same
        // query, one lambda further down.
        var viaLambda = CSharpSyntaxTree.ParseText(
            "class X { object M() { Func<ICorpusContextProvider, SearchService> f = c => new(c); return f; } }").GetRoot();
        viaLambda.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()
            .Select(Syntactic.CreatedTypeName).Should().Contain("SearchService",
                "the delegate's result type is what the lambda hands back, and the scan reads it");
    }

    /// <summary>
    /// Opening, closing and switching a corpus belong to the catalog, and only three files hold
    /// one: <c>Composition.cs</c> builds it, <c>LoadCorpusOperation</c> asks it to open a corpus
    /// and <c>ToolSet</c> closes it when the client goes away. Everything else, the queries, the
    /// sync gate and the completeness policy included, reads the open corpus through
    /// <c>ICorpusContextProvider</c>, which cannot open or close anything.
    ///
    /// The scan reads every simple name a file writes, not declared types: a field of
    /// <c>List&lt;CorpusCatalog&gt;</c>, <c>Lazy&lt;CorpusCatalog&gt;</c>,
    /// <c>Func&lt;CorpusCatalog&gt;</c> or <c>CorpusCatalog[]</c> holds one too, and
    /// <c>SimpleName</c> answers <c>List</c> for the first and nothing for the array.
    /// </summary>
    [Fact]
    public void OnlyCompositionLoadCorpusAndToolSet_HoldTheCatalog()
    {
        var holders = SourceTree.Files
            .Where(file => file.Name != "CorpusCatalog.cs")
            .Where(file => Names(file.Root).Any(name => name.Identifier.ValueText == "CorpusCatalog"))
            .Select(file => file.Relative)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        holders.Should().Equal(
            new[] { "Composition.cs", "Tools/LoadCorpusOperation.cs", "Tools/ToolSet.cs" },
            "the composition root builds the catalog, load_corpus asks it to open a corpus and the tool set "
            + "closes it; everything else reads the open corpus through ICorpusContextProvider");

        // The detector really does detect: the same scan over planted source
        // finds the catalog however it is wrapped, which is the point of
        // reading written names rather than declared types.
        foreach (var plant in new[]
                 {
                     "class X { private readonly CorpusCatalog _c; }",
                     "class X { private readonly List<CorpusCatalog> _c; }",
                     "class X { private readonly Lazy<CorpusCatalog> _c; }",
                     "class X { private readonly Func<CorpusCatalog> _c; }",
                     "class X { private readonly CorpusCatalog[] _c; }"
                 })
        {
            Names(CSharpSyntaxTree.ParseText(plant).GetRoot()).Select(n => n.Identifier.ValueText)
                .Should().Contain("CorpusCatalog", $"a fourth holder written as `{plant}` is one:");
        }
    }

    /// <summary>
    /// The gate is one object, and every tool verifies through it. The
    /// composition root builds exactly one <c>SyncGate</c> and hands that same
    /// identifier to all five operations as their first argument, so
    /// "has this corpus been verified for this call" has one answer per call
    /// rather than one per tool. This is read syntactically out of
    /// <c>Composition.cs</c>, where the wiring is written down.
    /// </summary>
    [Fact]
    public void EveryOperation_IsGivenTheOneSyncGate()
    {
        var operations = OperationTypeNames();
        operations.Should().HaveCount(5, "the scan is only meaningful while it finds the operations");

        var (gates, wired) = GateWiring(SourceTree.Named("Composition.cs").Root, operations);

        gates.Should().Equal(new[] { "sync" },
            "one gate is constructed in the whole of src/, and the root calls it `sync`");
        wired.Select(w => w.Operation).Should().BeEquivalentTo(operations,
            "the root builds every operation, and this scan reads every one it builds");

        var offenders = wired.Where(w => !string.Equals(w.Gate, gates[0], StringComparison.Ordinal))
            .Select(w => $"{w.Operation} is given `{w.Gate ?? "an expression"}` first, not `{gates[0]}`")
            .ToList();
        offenders.Should().BeEmpty(
            "every operation verifies through the one gate, so the gate is the first thing each of the "
            + "five is handed and it is the same object for all of them:\n" + string.Join("\n", offenders));

        // The detector really does detect: a second gate, built for one operation.
        var planted = CSharpSyntaxTree.ParseText(
            "class X { object M() { var sync = new SyncGate(c, e, f); var mine = new SyncGate(c, e, f); "
            + "return new MapOperation(mine, completeness, map); } }").GetRoot();
        var (plantedGates, plantedWiring) = GateWiring(planted, new[] { "MapOperation" });
        plantedGates.Should().Equal(new[] { "sync", "mine" }, "a second gate is found by exactly this scan");
        plantedWiring.Should().Equal(new[] { ("MapOperation", (string?)"mine") },
            "and so is the operation that was handed it instead of the one gate");
    }

    /// <summary>Every file under a path relative to <c>src/</c>.</summary>
    private static IEnumerable<SourceFile> FilesUnder(string prefix) =>
        SourceTree.Files.Where(f => f.Relative.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>The names of the top-level types declared under a path relative to <c>src/</c>.</summary>
    private static HashSet<string> TopLevelTypeNamesUnder(string prefix) =>
        FilesUnder(prefix)
            .SelectMany(f => f.Types.Where(t => t.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax))
            .Select(t => t.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Everything the composition root is the only place allowed to construct:
    /// the named services and the server's own collaborators, plus every top-level
    /// class under <c>src/Application/Queries</c> and every tool operation. Records are
    /// not in it — an answer record is data a query returns, and the thing that
    /// computes it is what may not be built twice.
    /// </summary>
    private static HashSet<string> ComposedTypeNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal)
        {
            "StderrLog", "ConnectorRegistry", "FormatRegistry", "CorpusContextHolder",
            "ProviderSet", "ModelStore", "ModelDownload", "LlamaRuntime",
            "CorpusCatalog", "SyncGate", "CompletenessPolicy", "CorpusStatistics", "EmbeddingWorker",
            "ToolSet", "ToolRegistry", "ToolCallDispatcher", "SessionNegotiator", "McpServer"
        };
        foreach (var file in FilesUnder("Application/Queries/"))
        {
            foreach (var type in file.Nodes<ClassDeclarationSyntax>()
                         .Where(t => t.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax))
            {
                names.Add(type.Identifier.ValueText);
            }
        }
        names.UnionWith(OperationTypeNames());
        return names;
    }

    /// <summary>
    /// The five operation classes: a concrete class under <c>src/Tools</c>
    /// whose base list names the tool contract, however that list is wrapped.
    /// </summary>
    private static HashSet<string> OperationTypeNames() =>
        SourceTree.InLayer("Tools")
            .SelectMany(file => file.Nodes<ClassDeclarationSyntax>())
            .Where(type => !type.Modifiers.Any(SyntaxKind.AbstractKeyword))
            .Where(type => type.BaseList?.Types.Select(b => Syntactic.SimpleName(b.Type))
                .Any(name => name is "ToolOperation" or "IToolOperation") == true)
            .Select(type => type.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// How a tree wires the sync gate: the identifiers it assigns a
    /// <c>new SyncGate(…)</c> to, in the order they are built, and, for every
    /// operation it constructs, the identifier written as that operation's
    /// first argument — null when the first argument is not a plain name, or
    /// when there is no argument at all.
    /// </summary>
    private static (List<string> Gates, List<(string Operation, string? Gate)> Wired) GateWiring(
        SyntaxNode root, ICollection<string> operations)
    {
        var gates = new List<string>();
        var wired = new List<(string, string?)>();

        foreach (var creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            var created = Syntactic.CreatedTypeName(creation);
            if (created == nameof(SyncGate))
            {
                gates.Add(creation.Ancestors().OfType<VariableDeclaratorSyntax>()
                    .FirstOrDefault()?.Identifier.ValueText ?? "<unnamed>");
            }
            if (created != null && operations.Contains(created))
            {
                var first = creation.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
                wired.Add((created, (first as IdentifierNameSyntax)?.Identifier.ValueText));
            }
        }
        return (gates, wired);
    }

    /// <summary>
    /// Every property a tree declares that has a <c>set</c> accessor, as
    /// <c>&lt;Type&gt;.&lt;Property&gt;</c>, with whether that setter is
    /// private — the difference between a type keeping its own state and a
    /// type something else fills in later. An <c>init</c> accessor is part of
    /// construction, not a second phase, and is not a setter here.
    /// </summary>
    private static IEnumerable<(PropertyDeclarationSyntax Property, string Name, bool PrivateSetter)>
        SettableProperties(SyntaxNode root)
    {
        foreach (var property in root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
        {
            var setter = property.AccessorList?.Accessors
                .FirstOrDefault(accessor => accessor.IsKind(SyntaxKind.SetAccessorDeclaration));
            if (setter == null)
                continue;
            var owner = property.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault();
            yield return (property, $"{owner?.Identifier.ValueText ?? "?"}.{property.Identifier.ValueText}",
                setter.Modifiers.Any(SyntaxKind.PrivateKeyword));
        }
    }

    /// <summary>Every simple name written in a tree, generic ones included.</summary>
    private static IEnumerable<SimpleNameSyntax> Names(SyntaxNode root) =>
        root.DescendantNodes().OfType<SimpleNameSyntax>();

    /// <summary>
    /// Warnings are errors, and a suppression carries its reason. The
    /// build property is checked as written, and every analyzer relaxed in
    /// .editorconfig — to none, silent or suggestion, all three of which mean
    /// "the build will not stop for this" — must have a comment line directly
    /// above it that actually says something: a bare '#' is not a reason.
    /// </summary>
    [Fact]
    public void WarningsAreErrors_AndEverySuppressionCarriesItsReason()
    {
        var props = File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "Directory.Build.props"));
        props.Should().Contain("<TreatWarningsAsErrors>true</TreatWarningsAsErrors>",
            "a warning is a defect that has not been triaged yet");
        props.Should().Contain("<AnalysisLevel>latest-recommended</AnalysisLevel>");
        props.Should().Contain("<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>");

        var lines = File.ReadAllLines(Path.Combine(TestCorpus.RepoRoot, ".editorconfig"));
        var silenced = new List<string>();
        var unexplained = new List<string>();

        for (var i = 0; i < lines.Length; i++)
        {
            var match = Regex.Match(lines[i], @"^dotnet_diagnostic\.(?<id>\w+)\.severity\s*=\s*(?<level>none|silent|suggestion)\s*$");
            if (!match.Success)
                continue;
            var id = match.Groups["id"].Value;
            silenced.Add(id);

            // The reason is the comment directly above, with no blank line between.
            var above = i > 0 ? lines[i - 1].TrimStart() : "";
            var reason = above.StartsWith('#') || above.StartsWith(';') ? above[1..].Trim() : null;
            if (reason == null || reason.Length < 20 || !reason.Any(char.IsLetter))
                unexplained.Add($"{id} ({match.Groups["level"].Value}): {(reason == null ? "no comment above it" : $"\"{reason}\"")}");
        }

        unexplained.Should().BeEmpty(
            "a suppression lives in .editorconfig with the reason it was relaxed, "
            + "written as a sentence on the line above it — not a '#' with nothing after it:\n"
            + string.Join("\n", unexplained));
        silenced.Should().Equal("CS1591", "CA1068", "CA1720", "CA1859", "CA1861", "CA1303", "CA1848", "CA1062", "CA2007");
    }

    private static SourceFile Planted(string relative, string source) =>
        new(relative, relative, source, (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(source).GetRoot());

    /// <summary>
    /// No pattern over text doclens did not write can backtrack. Every regular expression a file
    /// under <c>src/</c> builds or runs (<c>new Regex(…)</c>, a target-typed
    /// <c>Regex r = new(…)</c>, a static <c>Regex.Match</c>, <c>IsMatch</c>, <c>Matches</c>,
    /// <c>Replace</c>, <c>Split</c>, <c>Count</c> or <c>EnumerateMatches</c>, and a
    /// <c>[GeneratedRegex]</c>) passes <c>RegexOptions.NonBacktracking</c>, unless the allow-list
    /// below names it as a pattern over doclens's own text, with the reason. A timeout only bounds
    /// the damage: <c># a</c> and ten thousand spaces can run a backtracking Markdown heading
    /// pattern to its timeout on every call.
    /// </summary>
    [Fact]
    public void EveryRegexOverForeignText_IsNonBacktracking()
    {
        // "<file under src>:<member>" → why the text that pattern reads is doclens's own.
        // Empty: every pattern doclens runs reads a document, a remote answer,
        // a caller's argument, a setting or a message that quotes one of them.
        var allowed = new Dictionary<string, string>(StringComparer.Ordinal);

        var found = SourceTree.Files.SelectMany(f => RegexUses(SourceSemantics.Src, f)).ToList();
        found.Should().HaveCount(3, "the scan must find the patterns doclens runs: the three in LogText, "
            + "a run of one character class being a scan; a scan that finds none passes whatever the sources say");
        allowed.Keys.Except(found.Select(f => f.Key)).Should().BeEmpty("an allow-list entry names a pattern that exists");

        var offenders = found.Where(f => !f.NonBacktracking && !allowed.ContainsKey(f.Key)).Select(f => $"{f.Where} ({f.Key})").ToList();
        offenders.Should().BeEmpty("a pattern over text doclens did not write uses RegexOptions.NonBacktracking:\n"
            + string.Join("\n", offenders));

        // The detector really does detect: four ways to write a backtracking
        // pattern are reported as backtracking, the non-backtracking one is not, and the allow-list
        // key a planted pattern would need is the one the scan reports.
        var planted = SourceSemantics.SrcWith("Storage/Planted.cs", """
            using System.Text.RegularExpressions;
            partial class P
            {
                private static readonly Regex _a = new("a+", RegexOptions.IgnoreCase);
                private static readonly Regex _b = new Regex("b+");
                private static readonly Regex _c = new("c+", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase);
                string Own(string s) => Regex.Replace(s, "d+", "");
                [GeneratedRegex("e+")] private static partial Regex E();
            }
            """);
        var uses = RegexUses(planted.Compilation, planted.File).ToList();
        uses.Select(u => (u.Key, u.NonBacktracking)).Should().Equal(
            ("Storage/Planted.cs:_a", false), ("Storage/Planted.cs:_b", false), ("Storage/Planted.cs:_c", true),
            ("Storage/Planted.cs:Own", false), ("Storage/Planted.cs:E", false));
    }

    /// <summary>
    /// The non-backtracking rule is read as the compiler binds it, as the
    /// character-class rule is: a call is a regex when its method binds to
    /// <c>Regex</c>, however the type is written or aliased, and its options
    /// are the value the compiler gives the argument bound to <c>options</c>,
    /// wherever that constant is declared. A syntactic scan would miss an
    /// aliased <c>Regex</c>, refuse options named by a constant of another
    /// file, and let through an expression that spells NonBacktracking and is
    /// worth none of it.
    /// </summary>
    [Fact]
    public void TheNonBacktrackingRule_BindsRegex_AndReadsItsOptionsByValue()
    {
        var (compilation, files) = SourceSemantics.SrcWith(("Application/Planted.cs", """
            using System.Text.RegularExpressions;
            using R = System.Text.RegularExpressions.Regex;
            namespace DocLensMcp.Application;
            internal static class Planted
            {
                public static bool Aliased(string s) => R.IsMatch(s, "a+b");
                public static bool Constant(string s) => Regex.IsMatch(s, "a+b", PlantedOptions.Safe);
                public static bool Masked(string s) => Regex.IsMatch(s, "a+b", RegexOptions.NonBacktracking & RegexOptions.IgnoreCase);
                public static bool Qualified(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, "a+b", System.Text.RegularExpressions.RegexOptions.NonBacktracking);
                public static readonly Regex Named = new(options: RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, pattern: "a+b");
                public static bool Other(string s) => Lookalike.IsMatch(s, "a+b");
            }
            internal static class Lookalike
            {
                public static bool IsMatch(string input, string pattern) => input.Length > pattern.Length;
            }
            """), ("Application/PlantedOptions.cs", """
            using System.Text.RegularExpressions;
            namespace DocLensMcp.Application;
            internal static class PlantedOptions
            {
                public const RegexOptions Safe = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
            }
            """));
        SourceSemantics.Errors(compilation, files[0]).Should().BeEmpty("the plant is code that builds");

        RegexUses(compilation, files[0]).Select(u => (u.Key, u.NonBacktracking)).Should().Equal(
            new[]
            {
                ("Application/Planted.cs:Aliased", false), ("Application/Planted.cs:Constant", true), ("Application/Planted.cs:Masked", false),
                ("Application/Planted.cs:Qualified", true), ("Application/Planted.cs:Named", true)
            }, "every call bound to Regex is read, with its options' constant value, and a method of the same name on another type is not");
    }

    /// <summary>
    /// A run of one character class, a pattern that is <c>[…]+</c> and nothing else, is a scan,
    /// not a regex. The .NET 10 NonBacktracking engine can return <c>x"</c> as the last word of
    /// <c>NOT AND "x"</c> for <c>[\p{L}\p{N}_]+</c>, intermittently and only in a full test run;
    /// a scan cannot.
    /// </summary>
    [Fact]
    public void NoCharacterClassRun_IsLeftToARegex()
    {
        var runs = SourceTree.Files.AsParallel().SelectMany(f => CharacterClassRuns(SourceSemantics.Src, f).ToList()).ToList();
        runs.Should().BeEmpty("a run of one character class is WordRuns, not a regex:\n" + string.Join("\n", runs));

        var planted = SourceSemantics.SrcWith("Application/Planted.cs", """
            using System.Text.RegularExpressions;
            partial class P
            {
                private static readonly Regex _token = new(@"[\p{L}\p{N}_]+", RegexOptions.NonBacktracking);
                string Slug(string s) => Regex.Replace(s, "[^a-z0-9]+", "-", RegexOptions.NonBacktracking);
                bool Word(string s) => Regex.IsMatch(s, @"\bword\b", RegexOptions.NonBacktracking);
                bool Quoted(string s) => Regex.IsMatch(s, "\"[^\"]*\"", RegexOptions.NonBacktracking);
            }
            """);
        CharacterClassRuns(planted.Compilation, planted.File).Should().HaveCount(2, "the constructed run and the static one are found, and a real pattern is not");

        // Other spellings of the same run: a class escape, a property, a star, a counted repeat, and a generated regex.
        var spelled = SourceSemantics.SrcWith("Application/Planted.cs", """
            using System.Text.RegularExpressions;
            partial class P
            {
                private static readonly Regex _words = new(@"\w+", RegexOptions.NonBacktracking);
                string[] Letters(string s) => Regex.Matches(s, @"\p{L}+", RegexOptions.NonBacktracking).Select(m => m.Value).ToArray();
                string Gaps(string s) => Regex.Replace(s, "[^a-z]*", "-", RegexOptions.NonBacktracking);
                bool Digits(string s) => Regex.IsMatch(s, "[0-9]{1,}", RegexOptions.NonBacktracking);
                [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.NonBacktracking)]
                private static partial Regex Runs();
            }
            """);
        CharacterClassRuns(spelled.Compilation, spelled.File).Select(r => r[(r.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().BeEquivalentTo(
            new[] { @"\w+", @"\p{L}+", "[^a-z]*", "[0-9]{1,}", @"[\p{L}\p{N}]+" }, "every spelling of one class repeated is found");

        // Spellings the compiler resolves: Regex named in full and by an alias, a pattern that is a constant of
        // another file, an inline option in front of the class, a group of one class repeated, and a named argument.
        // A method of the same name on another type is not a regex, and a pattern that says more than one class is not a run.
        var (compilation, files) = SourceSemantics.SrcWith(("Application/Planted.cs", """
            using System.Text.RegularExpressions;
            using R = System.Text.RegularExpressions.Regex;
            namespace DocLensMcp.Application;
            internal static class Planted
            {
                public static string[] Split(string s) => System.Text.RegularExpressions.Regex.Split(s, "[^a-z]+", RegexOptions.NonBacktracking);
                public static bool Aliased(string s) => R.IsMatch(s, @"\w+", RegexOptions.NonBacktracking);
                public static readonly Regex Constructed = new(PlantedPatterns.Word, RegexOptions.NonBacktracking);
                public static bool Insensitive(string s) => Regex.IsMatch(s, "(?i)[a-z]+", RegexOptions.NonBacktracking);
                public static bool Grouped(string s) => Regex.IsMatch(s, @"(\w)+", RegexOptions.NonBacktracking);
                public static bool Named(string s) => Regex.IsMatch(pattern: @"\d+", input: s, options: RegexOptions.NonBacktracking);
                public static bool Other(string s) => Lookalike.IsMatch(s, "[a-z]+");
                public static bool Word(string s) => Regex.IsMatch(s, @"\bword\b", RegexOptions.NonBacktracking);
            }
            internal static class Lookalike
            {
                public static bool IsMatch(string input, string pattern) => input.Length > pattern.Length;
            }
            """), ("Application/PlantedPatterns.cs", """
            namespace DocLensMcp.Application;
            internal static class PlantedPatterns
            {
                public const string Word = "[a-z]+";
            }
            """));
        SourceSemantics.Errors(compilation, files[0]).Should().BeEmpty("the plant is code that builds");
        CharacterClassRuns(compilation, files[0]).Select(r => r[(r.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().Equal(
            new[] { "[^a-z]+", @"\w+", "[a-z]+", "(?i)[a-z]+", @"(\w)+", @"\d+" }, "every call bound to Regex is read, with the pattern's constant value");

        // A group that holds one class repeated (captured, not captured, named, with options of its own,
        // or inside another group) is the same run. A pattern that says more than one class is not.
        var grouped = SourceSemantics.SrcWith("Application/Planted.cs", """
            using System.Text.RegularExpressions;
            namespace DocLensMcp.Application;
            internal static class Planted
            {
                public static bool Captured(string s) => Regex.IsMatch(s, @"(\d+)", RegexOptions.NonBacktracking);
                public static bool Uncaptured(string s) => Regex.IsMatch(s, @"(?:\w+)", RegexOptions.NonBacktracking);
                public static bool Optioned(string s) => Regex.IsMatch(s, "(?i:[a-z]+)", RegexOptions.NonBacktracking);
                public static bool Named(string s) => Regex.IsMatch(s, @"(?<word>\p{L}+)", RegexOptions.NonBacktracking);
                public static bool Nested(string s) => Regex.IsMatch(s, @"((?:\s*))", RegexOptions.NonBacktracking);
                public static bool Date(string s) => Regex.IsMatch(s, @"^\d{4}-\d{2}-\d{2}$", RegexOptions.NonBacktracking);
                public static string[] Commas(string s) => Regex.Split(s, @"\s*,\s*", RegexOptions.NonBacktracking);
                public static bool Code(string s) => Regex.IsMatch(s, "[a-z]+\\d+", RegexOptions.NonBacktracking);
                public static string[] Lines(string s) => Regex.Split(s, @"\r?\n", RegexOptions.NonBacktracking);
                public static bool Pair(string s) => Regex.IsMatch(s, "[a-z]{2}", RegexOptions.NonBacktracking);
                public static bool Word(string s) => Regex.IsMatch(s, @"(\w+)-(\w+)", RegexOptions.NonBacktracking);
            }
            """);
        SourceSemantics.Errors(grouped.Compilation, grouped.File).Should().BeEmpty("the plant is code that builds");
        CharacterClassRuns(grouped.Compilation, grouped.File).Select(r => r[(r.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().Equal(
            new[] { @"(\d+)", @"(?:\w+)", "(?i:[a-z]+)", @"(?<word>\p{L}+)", @"((?:\s*))" }, "a group holding one class repeated is that run");
    }

    /// <summary>
    /// Where a file builds or runs a regex whose pattern is one character class, repeated: every
    /// call and creation whose method binds to <c>System.Text.RegularExpressions.Regex</c>, however
    /// the type is written or aliased, and every <c>[GeneratedRegex]</c>, the pattern read as the
    /// constant the compiler binds its argument to, wherever it is declared.
    /// </summary>
    private static IEnumerable<string> CharacterClassRuns(CSharpCompilation compilation, SourceFile file)
    {
        var model = compilation.GetSemanticModel(file.Root.SyntaxTree);
        static bool IsRegex(ITypeSymbol? type) => type?.ToDisplayString() is "System.Text.RegularExpressions.Regex";
        static SyntaxNode? Pattern(IEnumerable<IArgumentOperation> arguments) =>
            arguments.FirstOrDefault(a => a.Parameter?.Name == "pattern")?.Value.Syntax;
        foreach (var node in file.Root.DescendantNodes())
        {
            var pattern = node switch
            {
                InvocationExpressionSyntax call when model.GetOperation(call) is IInvocationOperation bound && IsRegex(bound.TargetMethod.ContainingType) =>
                    Pattern(bound.Arguments),
                BaseObjectCreationExpressionSyntax creation when model.GetOperation(creation) is IObjectCreationOperation { Constructor: { } made } built
                                                                  && IsRegex(made.ContainingType) => Pattern(built.Arguments),
                AttributeSyntax attribute when model.GetSymbolInfo(attribute).Symbol?.ContainingType.ToDisplayString()
                                                   is "System.Text.RegularExpressions.GeneratedRegexAttribute" =>
                    attribute.ArgumentList?.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "pattern")?.Expression
                    ?? attribute.ArgumentList?.Arguments.FirstOrDefault(a => a.NameColon == null && a.NameEquals == null)?.Expression,
                _ => null
            };
            if (pattern is ExpressionSyntax expression && model.GetConstantValue(expression).Value is string value && IsOneClassRepeated(value))
                yield return $"{file.Where(node)}: {value}";
        }
    }

    /// <summary>
    /// Whether a pattern is one run of one character class and nothing else,
    /// after any inline options such as <c>(?i)</c>:
    /// a class — a bracket expression, a class escape (<c>\w</c>, <c>\d</c>,
    /// <c>\s</c> and their negations), a Unicode property (<c>\p{…}</c>,
    /// <c>\P{…}</c>) or <c>.</c>, alone or as the one thing a group holds —
    /// repeated without an upper bound or up to more than one (<c>+</c>,
    /// <c>*</c>, <c>{n,}</c>, <c>{n,m}</c>, lazy or not); or a group that holds
    /// such a run and nothing else, <c>(\d+)</c>, <c>(?:\w+)</c>,
    /// <c>(?i:[a-z]+)</c> or named, repeated again or not.
    /// </summary>
    internal static bool IsOneClassRepeated(string pattern) => RunEnd(pattern, InlineOptionsEnd(pattern, 0)) == pattern.Length;

    /// <summary>Where a run of one class that starts at <paramref name="start"/> ends, or -1.</summary>
    private static int RunEnd(string pattern, int start)
    {
        var one = OneClass(pattern, start);
        if (one > 0)
            return RepeatEnd(pattern, one, again: false);
        var body = start < pattern.Length && pattern[start] == '(' ? GroupBody(pattern, start) : -1;
        var inner = body < 0 ? -1 : RunEnd(pattern, InlineOptionsEnd(pattern, body));
        if (inner < 0 || inner >= pattern.Length || pattern[inner] != ')')
            return -1;
        return RepeatEnd(pattern, inner + 1, again: true) is var repeated and > 0 ? repeated : inner + 1;
    }

    /// <summary>
    /// Where the quantifier at <paramref name="at"/> ends, its lazy mark
    /// included, or -1: <c>+</c>, <c>*</c>, <c>{n,}</c> or <c>{n,m}</c> with
    /// m over one make a run of a class; a run repeated <paramref name="again"/>
    /// stays one by any quantifier, <c>?</c> and <c>{n}</c> too.
    /// </summary>
    private static int RepeatEnd(string pattern, int at, bool again)
    {
        if (at >= pattern.Length)
            return -1;
        int end;
        if (pattern[at] is '+' or '*' || (again && pattern[at] == '?'))
        {
            end = at + 1;
        }
        else if (pattern[at] == '{' && pattern.IndexOf('}', at) is var close and > 0)
        {
            var bounds = pattern[(at + 1)..close].Split(',');
            var counted = int.TryParse(bounds[0], out _) && bounds.Length switch
            {
                1 => again,
                2 => bounds[1].Length == 0 || (int.TryParse(bounds[1], out var most) && most > 1),
                _ => false
            };
            if (!counted)
                return -1;
            end = close + 1;
        }
        else
        {
            return -1;
        }
        return end < pattern.Length && pattern[end] == '?' ? end + 1 : end;
    }

    /// <summary>Where the inline options at <paramref name="start"/> — <c>(?i)</c>, <c>(?im-sx)</c>, one after another — end.</summary>
    private static int InlineOptionsEnd(string pattern, int start)
    {
        var at = start;
        while (pattern.AsSpan(at).StartsWith("(?") && pattern.IndexOf(')', at) is var close and > 0
               && pattern[(at + 2)..close] is { Length: > 0 } options && options.All(c => "imnsx-".Contains(c)))
            at = close + 1;
        return at;
    }

    /// <summary>
    /// Where one character class that starts at <paramref name="start"/> ends
    /// — the class itself, or a group holding it and nothing else, captured,
    /// named, or not, or with its own options — or -1.
    /// </summary>
    private static int OneClass(string pattern, int start)
    {
        if (start >= pattern.Length || pattern[start] != '(')
            return ClassEnd(pattern, start);
        var inner = GroupBody(pattern, start);
        var end = inner < 0 ? -1 : ClassEnd(pattern, inner);
        return end > 0 && end < pattern.Length && pattern[end] == ')' ? end + 1 : -1;
    }

    /// <summary>
    /// Where the body of the group opening at <paramref name="start"/> begins
    /// — after <c>(</c>, <c>(?:</c>, <c>(?&lt;name&gt;</c>, <c>(?'name'</c> or
    /// <c>(?i:</c> — or -1 for a lookaround, an atomic group or a comment.
    /// </summary>
    private static int GroupBody(string pattern, int start)
    {
        var at = start + 1;
        if (at >= pattern.Length || pattern[at] != '?')
            return at;
        if (++at >= pattern.Length)
            return -1;
        char? close = pattern[at] switch
        {
            '<' when at + 1 < pattern.Length && pattern[at + 1] is not ('=' or '!') => '>',
            '\'' => '\'',
            _ => null
        };
        if (close != null)
            return pattern.IndexOf(close.Value, at + 1) is var end and >= 0 ? end + 1 : -1;
        while (at < pattern.Length && "imnsx-".Contains(pattern[at]))
            at++;
        return at < pattern.Length && pattern[at] == ':' ? at + 1 : -1;
    }

    /// <summary>Where the character class that starts at <paramref name="start"/> ends, or -1 when none starts there.</summary>
    private static int ClassEnd(string pattern, int start)
    {
        if (start >= pattern.Length)
            return -1;
        switch (pattern[start])
        {
            case '.':
                return start + 1;
            case '\\' when start + 1 < pattern.Length:
                if (pattern[start + 1] is 'w' or 'W' or 'd' or 'D' or 's' or 'S')
                    return start + 2;
                if (pattern[start + 1] is 'p' or 'P' && start + 2 < pattern.Length && pattern[start + 2] == '{' && pattern.IndexOf('}', start) is var brace and > 0)
                    return brace + 1;
                return -1;
            case '[':
                var i = start + 1;
                if (i < pattern.Length && pattern[i] == '^')
                    i++;
                // A ']' first in the class is the character itself.
                if (i < pattern.Length && pattern[i] == ']')
                    i++;
                while (i < pattern.Length)
                {
                    if (pattern[i] == '\\')
                        i += 2;
                    else if (pattern[i] == '[' && i > 0 && pattern[i - 1] == '-')
                        i = ClassEnd(pattern, i) is var inner and > 0 ? inner : pattern.Length;
                    else if (pattern[i] == ']')
                        return i + 1;
                    else
                        i++;
                }
                return -1;
            default:
                return -1;
        }
    }

    /// <summary>
    /// Every regular expression a file builds or runs, keyed by the member it
    /// sits in, and whether it passes <c>RegexOptions.NonBacktracking</c>, read
    /// as the compiler binds it: every creation of
    /// <c>Regex</c> and every call bound to one of its members that takes a
    /// pattern, however the type is written or aliased, and every
    /// <c>[GeneratedRegex]</c>, its options the constant value the compiler
    /// gives the argument bound to <c>options</c>, wherever it is declared.
    /// </summary>
    private static IEnumerable<(string Where, string Key, bool NonBacktracking)> RegexUses(CSharpCompilation compilation, SourceFile file)
    {
        var model = compilation.GetSemanticModel(file.Root.SyntaxTree);
        static bool IsRegex(ITypeSymbol? type) => type?.ToDisplayString() is "System.Text.RegularExpressions.Regex";
        static bool Safe(object? options) => options != null && (Convert.ToInt64(options, System.Globalization.CultureInfo.InvariantCulture)
            & (long)RegexOptions.NonBacktracking) != 0;
        static object? Options(IEnumerable<IArgumentOperation> arguments) =>
            arguments.FirstOrDefault(a => a.Parameter?.Name == "options")?.Value.ConstantValue is { HasValue: true } value ? value.Value : null;
        object? AttributeOptions(AttributeSyntax attribute, IMethodSymbol constructor)
        {
            var arguments = attribute.ArgumentList?.Arguments ?? default;
            for (var i = 0; i < arguments.Count; i++)
            {
                var argument = arguments[i];
                var name = argument.NameColon?.Name.Identifier.ValueText
                           ?? (argument.NameEquals == null && i < constructor.Parameters.Length ? constructor.Parameters[i].Name : null);
                if (name == "options")
                    return model.GetConstantValue(argument.Expression) is { HasValue: true } value ? value.Value : null;
            }
            return null;
        }
        string Key(SyntaxNode node)
        {
            var member = node.Ancestors().FirstOrDefault(a => a is MemberDeclarationSyntax and not BaseTypeDeclarationSyntax);
            var name = member switch
            {
                FieldDeclarationSyntax field => field.Declaration.Variables.First().Identifier.ValueText,
                MethodDeclarationSyntax method => method.Identifier.ValueText,
                PropertyDeclarationSyntax property => property.Identifier.ValueText,
                ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
                _ => "?"
            };
            return $"{file.Relative}:{name}";
        }

        foreach (var node in file.Root.DescendantNodes())
        {
            (bool Found, object? Options) use = node switch
            {
                InvocationExpressionSyntax call when model.GetOperation(call) is IInvocationOperation bound
                                                     && IsRegex(bound.TargetMethod.ContainingType)
                                                     && bound.TargetMethod.Parameters.Any(p => p.Name == "pattern") =>
                    (true, Options(bound.Arguments)),
                BaseObjectCreationExpressionSyntax creation when model.GetOperation(creation) is IObjectCreationOperation { Constructor: { } made } built
                                                                  && IsRegex(made.ContainingType) => (true, Options(built.Arguments)),
                AttributeSyntax attribute when model.GetSymbolInfo(attribute).Symbol is IMethodSymbol constructor
                                               && constructor.ContainingType.ToDisplayString() is "System.Text.RegularExpressions.GeneratedRegexAttribute" =>
                    (true, AttributeOptions(attribute, constructor)),
                _ => (false, null)
            };
            if (use.Found)
                yield return (file.Where(node), Key(node), Safe(use.Options));
        }
    }

    /// <summary>The member an assignment writes to: <c>Reasons</c> for both <c>Reasons =</c> and <c>x.Reasons =</c>.</summary>
    private static string? AssignedName(ExpressionSyntax left) => left switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        _ => null
    };

    /// <summary>
    /// The one edit a tool may make: <c>meta with { Reasons = meta.Reasons.Concat(…).ToArray() }</c>,
    /// where the receiver of the <c>with</c> and the receiver of <c>.Reasons.Concat</c>
    /// are the same value — so the append can only add to the list the policy built.
    /// </summary>
    private static bool IsSanctionedAppend(AssignmentExpressionSyntax assignment)
    {
        if (assignment.Parent is not InitializerExpressionSyntax initializer)
            return false;
        if (initializer.Parent is not WithExpressionSyntax with)
            return false;
        if (with.Expression is not IdentifierNameSyntax receiver)
            return false;

        return assignment.Right is InvocationExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "ToArray",
                Expression: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "Concat",
                        Expression: MemberAccessExpressionSyntax
                        {
                            Name.Identifier.ValueText: "Reasons",
                            Expression: IdentifierNameSyntax source
                        }
                    }
                }
            }
        } && source.Identifier.ValueText == receiver.Identifier.ValueText;
    }

    /// <summary>
    /// Nothing in a production type exists for a test; tests reach those paths through test
    /// implementations of production interfaces. An optional parameter of a constructor, or of a
    /// factory (a static method returning a type <c>src</c> declares), that no call under
    /// <c>src</c> outside the test entry points supplies, or supplies only with its default, is a
    /// seam kept for a test; the composition root's own parameters are exempt. A parameter named
    /// for a fault, a forced outcome or a probe, a static <c>AsyncLocal</c> a test sets to change
    /// what production code does, and a call to a test entry point from anywhere under
    /// <c>src/</c> but the composition root are test machinery too.
    /// </summary>
    [Fact]
    public void NoProductionType_HasATestOnlyParameter()
    {
        var offenders = ParametersOnlyATestSupplies(SourceSemantics.Src, SourceTree.Files)
            .Concat(SourceTree.Files.SelectMany(file => TestMachinery(file.Root, file.Relative)
                .Select(finding => $"{file.Where(finding.Node)}: {finding.What}"))).ToList();

        offenders.Should().BeEmpty("a test reaches a path through a test implementation "
            + "of a production interface, never through a parameter or a switch of the production type's own:\n"
            + string.Join("\n", offenders));

        // The detector really does detect: each shape it refuses, planted.
        var planted = CSharpSyntaxTree.ParseText("""
            class Dispatcher { Dispatcher(System.Threading.CancellationToken forcedCancellation, System.Exception? forcedFault) { } }
            class Server { Server(System.Exception? routeFault = null) { } }
            class Arguments { internal static readonly System.Threading.AsyncLocal<object?> ProbeLog = new(); }
            class Harness { object M() => Composition.ForTests(null!); }
            """).GetRoot();
        TestMachinery(planted, "Planted.cs").Select(f => f.What).Should().Equal(
            "parameter forcedCancellation", "parameter forcedFault", "parameter routeFault",
            "AsyncLocal", "calls Composition.ForTests");

        // And by what production supplies, whatever a parameter is called: a client production builds with no
        // HttpClient, or with the default written out, a writer only a test entry point hands in, and a factory's
        // writer nothing hands in are each refused; a count production passes is not.
        var (compilation, files) = SourceSemantics.SrcWith(("Planted/Endpoint.cs", """
            namespace DocLensMcp.Planted;

            internal sealed class Endpoint
            {
                public Endpoint(string url, System.Net.Http.HttpClient? http = null, System.IO.TextWriter? output = null, int retries = 3) { }

                public static Endpoint Of(string url, System.IO.TextWriter? trace = null) => new(url, http: null, retries: 5);
            }

            internal static class Wiring
            {
                public static Endpoint Build() => Endpoint.Of("https://example.com");
            }

            internal static class Composition
            {
                public static Endpoint ForTests(System.IO.TextWriter output) => new("https://example.com", output: output);
            }
            """));
        SourceSemantics.Errors(compilation, files[0]).Should().BeEmpty();
        ParametersOnlyATestSupplies(compilation, files).Should().Equal(
            "Planted/Endpoint.cs:5: parameter http of Endpoint.Endpoint(string, HttpClient?, TextWriter?, int) is supplied by no call outside the test entry points",
            "Planted/Endpoint.cs:5: parameter output of Endpoint.Endpoint(string, HttpClient?, TextWriter?, int) is supplied by no call outside the test entry points",
            "Planted/Endpoint.cs:7: parameter trace of Endpoint.Of(string, TextWriter?) is supplied by no call outside the test entry points");
    }

    /// <summary>
    /// Every optional parameter of a constructor or a factory declared in
    /// <paramref name="files"/>, except the composition root's own, that no call in
    /// the compilation outside <c>Composition.ForTests</c> and
    /// <c>Composition.ServerForTests</c> supplies: an argument bound to it that
    /// is not its default written out, or the method handed on as a delegate.
    /// </summary>
    private static IEnumerable<string> ParametersOnlyATestSupplies(CSharpCompilation compilation, IReadOnlyList<SourceFile> files)
    {
        var supplied = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                if (node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } holder
                    && model.GetDeclaredSymbol(holder) is { ContainingType.Name: "Composition", Name: "ForTests" or "ServerForTests" })
                    continue;
                var operation = model.GetOperation(node);
                if (operation is IMethodReferenceOperation reference)
                    supplied.UnionWith(reference.Method.OriginalDefinition.Parameters);
                var arguments = operation switch
                {
                    IInvocationOperation call => call.Arguments,
                    IObjectCreationOperation creation => creation.Arguments,
                    IAttributeOperation { Operation: IObjectCreationOperation creation } => creation.Arguments,
                    _ => ImmutableArray<IArgumentOperation>.Empty
                };
                foreach (var argument in arguments.Where(a => a.Parameter != null && a.ArgumentKind != ArgumentKind.DefaultValue && !IsItsDefault(a)))
                    supplied.Add(argument.Parameter!.OriginalDefinition);
            }
        }
        foreach (var file in files)
        {
            var model = compilation.GetSemanticModel(file.Root.SyntaxTree);
            foreach (var syntax in file.Nodes<ParameterSyntax>())
            {
                if (model.GetDeclaredSymbol(syntax) is not { IsOptional: true, ContainingSymbol: IMethodSymbol method } parameter
                    || method.ContainingType.ToDisplayString() == "DocLensMcp.Composition"
                    || !(method.MethodKind == MethodKind.Constructor
                         || (method.IsStatic && method.MethodKind == MethodKind.Ordinary && DeclaredInSrc(method.ReturnType, compilation)))
                    || supplied.Contains(parameter.OriginalDefinition))
                    continue;
                yield return $"{file.Where(syntax)}: parameter {parameter.Name} of {method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)} "
                    + "is supplied by no call outside the test entry points";
            }
        }
    }

    /// <summary>Whether an argument is its parameter's default written out: <c>null</c> where the default is null, <c>default</c>, the same constant.</summary>
    private static bool IsItsDefault(IArgumentOperation argument)
    {
        var value = argument.Value;
        while (value is IConversionOperation conversion)
            value = conversion.Operand;
        return value is IDefaultValueOperation
               || (argument.Parameter is { HasExplicitDefaultValue: true } parameter && value.ConstantValue.HasValue
                   && Equals(value.ConstantValue.Value, parameter.ExplicitDefaultValue));
    }

    /// <summary>Whether a type is one the compilation declares, or holds one — as a tuple's element, a type argument or an array's element.</summary>
    private static bool DeclaredInSrc(ITypeSymbol type, CSharpCompilation compilation) => type switch
    {
        IArrayTypeSymbol array => DeclaredInSrc(array.ElementType, compilation),
        INamedTypeSymbol named => SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, compilation.Assembly)
                                  || named.TypeArguments.Any(argument => DeclaredInSrc(argument, compilation)),
        _ => false
    };

    /// <summary>What in one file is a test's machinery: a parameter named for a fault, a forced outcome or a probe; an <c>AsyncLocal</c>; a call to the test entry point.</summary>
    private static IEnumerable<(SyntaxNode Node, string What)> TestMachinery(SyntaxNode root, string relative)
    {
        foreach (var parameter in root.DescendantNodes().OfType<ParameterSyntax>())
        {
            var name = parameter.Identifier.ValueText;
            // "forced" alone is a production word — load_corpus force rebuilds an index — so a
            // forced outcome is "forced" and what it forces: forcedFault, forcedCancellation.
            if (name.Contains("fault", StringComparison.OrdinalIgnoreCase)
                || (name.StartsWith("forced", StringComparison.Ordinal) && name.Length > 6 && char.IsUpper(name[6]))
                || name.StartsWith("probe", StringComparison.OrdinalIgnoreCase))
                yield return (parameter, $"parameter {name}");
        }
        foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>().Where(n => n.Identifier.ValueText == "AsyncLocal"))
            yield return (name, "AsyncLocal");
        if (relative == "Composition.cs")
            yield break;
        foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                     .Where(m => m.Name.Identifier.ValueText is "ForTests" or "ServerForTests"))
            yield return (access, $"calls Composition.{access.Name.Identifier.ValueText}");
    }

    /// <summary>
    /// True when an anonymous object is part of a published tool schema: it
    /// sits inside the initializer of a <c>ToolDefinition</c> property, and the
    /// path from the object up to that initializer crosses no lambda or local
    /// function. A schema is a document the property is initialized with; code
    /// that runs later is not part of it, whatever it is nested in.
    /// </summary>
    private static bool InsideAToolSchema(SyntaxNode anonymous)
    {
        for (var node = anonymous.Parent; node != null; node = node.Parent)
        {
            if (node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                return false;
            if (node is EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property })
                return Syntactic.SimpleName(property.Type) == nameof(ToolDefinition);
            if (node is MemberDeclarationSyntax)
                return false;
        }
        return false;
    }
}
