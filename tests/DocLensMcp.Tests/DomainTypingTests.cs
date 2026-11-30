using System.Text.Json;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DocLensMcp.Tests;

/// <summary>
/// The values the wire and the schema already constrain, typed in the code
/// that carries them. A string can hold "best-effort" or "Removed"; an enum
/// cannot, and the wire spelling is pinned separately so making the type
/// stricter never changes what a client reads.
/// </summary>
public sealed class DomainTypingTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    [Fact]
    public void Completeness_SerialisesAsExactlyTheTwoWireSpellings()
    {
        JsonSerializer.Serialize(new ResponseMetadata { Completeness = Completeness.Complete }, Json.WireOptions)
            .Should().Contain("\"completeness\":\"complete\"");
        JsonSerializer.Serialize(new ResponseMetadata { Completeness = Completeness.BestEffort }, Json.WireOptions)
            .Should().Contain("\"completeness\":\"best_effort\"");

        Enums.Wire(Completeness.Complete).Should().Be("complete");
        Enums.Wire(Completeness.BestEffort).Should().Be("best_effort");
        Enums.ParseCompleteness("complete").Should().Be(Completeness.Complete);
        Enums.ParseCompleteness("best_effort").Should().Be(Completeness.BestEffort);

        var unknown = () => Enums.ParseCompleteness("partial");
        unknown.Should().Throw<ArgumentOutOfRangeException>("the parse is strict, like every other one in Enums");
    }

    [Fact]
    public void ADefaultResponseMetadata_IsBestEffort()
    {
        new ResponseMetadata().Completeness.Should().Be(Completeness.BestEffort,
            "an answer is complete only when something said so");
    }

    [Fact]
    public void AUnitState_IsOneOfTheTwoTheSchemaAllows()
    {
        Enums.ParseUnitState("ok").Should().Be(UnitState.Ok);
        Enums.ParseUnitState("removed").Should().Be(UnitState.Removed);

        var unknown = () => Enums.ParseUnitState("pending");
        unknown.Should().Throw<ArgumentOutOfRangeException>();

        CorpusSchema.Statements.Should().Contain("CHECK (state IN ('ok','removed'))",
            "the enum exists because the schema already constrains the column");
    }

    [Fact]
    public async Task ALoadedSection_ReadsBackTyped_AndStillStoresTheString()
    {
        using var service = await _corpus.LoadedAsync();

        service.Store.Scalar<string>("SELECT state FROM units LIMIT 1").Should().Be("ok", "the database still holds the string the CHECK constrains");
        service.Corpus.Units.LiveInSource("docs/workers.md").Select(u => u.State).Should().OnlyContain(s => s == UnitState.Ok);
    }

    [Fact]
    public void NoTimestampIsWrittenOutsideTimestamps()
    {
        // Every stored and reported instant is the one spelling Timestamps
        // formats. A DateTime.Now anywhere else is a second spelling waiting
        // to be compared against the first.
        var offenders = SourceTree.Files
            .Where(f => f.Layer.Length > 0 && f.Name != "Timestamps.cs")
            .Where(f => f.Text.Contains("DateTime.Now", StringComparison.Ordinal)
                        || f.Text.Contains("DateTime.UtcNow", StringComparison.Ordinal))
            .Select(f => f.Relative)
            .ToList();

        offenders.Should().BeEmpty("timestamps go through Domain/Timestamps.cs:\n" + string.Join("\n", offenders));
        Timestamps.Format(TestCorpus.FixedNow).Should().Be("2026-09-18T12:00:00.000Z");
    }

    /// <summary>
    /// Nothing compares <c>Completeness</c> as text. A <c>== "complete"</c> works only while
    /// <c>Enums.Wire</c> spells it that way, so it fails here instead: a check of whether an answer is
    /// complete must not be one rename of a wire spelling away from quietly counting nothing.
    /// </summary>
    [Fact]
    public void NoCompletenessIsComparedByItsWireSpelling()
    {
        var spellings = new[] { "complete", "best_effort" };
        var offenders = new List<string>();
        var comparisons = 0;
        foreach (var file in SourceTree.Files.Where(f => f.Layer.Length > 0 && f.Name != "Enums.cs"))
        {
            foreach (var comparison in file.Nodes<BinaryExpressionSyntax>())
            {
                if (!comparison.IsKind(SyntaxKind.EqualsExpression) && !comparison.IsKind(SyntaxKind.NotEqualsExpression))
                    continue;
                comparisons++;
                foreach (var side in new[] { comparison.Left, comparison.Right })
                {
                    if (side is LiteralExpressionSyntax literal
                        && literal.IsKind(SyntaxKind.StringLiteralExpression)
                        && spellings.Contains(literal.Token.ValueText, StringComparer.Ordinal))
                    {
                        offenders.Add($"{file.Where(comparison)}: {comparison}");
                    }
                }
            }
        }

        comparisons.Should().BeGreaterThan(50, "an empty scan would pass whatever the sources said");
        offenders.Should().BeEmpty("compare the enum, not its wire spelling:" + Environment.NewLine
            + string.Join(Environment.NewLine, offenders));
    }
}
