using System.Text.Json.Nodes;
using FluentAssertions;

namespace DocLensMcp.Tests;

// Gold is written as (document, quote); the relevant ids of a question are the keys of the units its quotes
// lie in, found in the units the index holds with whitespace read as one space, so gold does not depend on
// how text is cut. A quote the corpus does not hold exactly once stops the eval, naming the question.
public sealed class GoldUnitsTests
{
    private static readonly IReadOnlyList<StoredUnit> _guide = new[]
    {
        new StoredUnit("guide.md#Guide", "Read this first."),
        new StoredUnit("guide.md#Guide / Setup", "Install the tool.\nThen run it once\tto build the index."),
        new StoredUnit("guide.md#Guide / Use", "Search with a question.  Open a hit by its key."),
    };

    private static GoldSet Gold(params (string Id, string Document, string Quote)[] answers) =>
        new(answers.Select(a => new GoldQuestion(a.Id, "a question", Array.Empty<GoldVariant>(), new[] { new GoldAnswer(a.Document, a.Quote) }))
            .ToList());

    private static IReadOnlyList<StoredUnit>? Guide(string document) => document == "guide.md" ? _guide : null;

    private static List<string> Texts => _guide.Select(u => u.Text).ToList();

    [Fact]
    public void AQuoteInOneUnit_IsThatUnit()
    {
        var relevant = GoldUnits.Of(Gold(("q", "guide.md", "Install the tool.")), Guide);

        relevant["q"].Should().BeEquivalentTo(new[] { "guide.md#Guide / Setup" });
    }

    [Fact]
    public void AQuoteThatCrossesIntoTheNextUnit_IsBothUnits()
    {
        var relevant = GoldUnits.Of(Gold(("q", "guide.md", "to build the index. Search with a question.")), Guide);

        relevant["q"].Should().BeEquivalentTo(new[] { "guide.md#Guide / Setup", "guide.md#Guide / Use" });
    }

    [Fact]
    public void AQuoteWhoseWhitespaceDiffers_IsFound()
    {
        // The unit breaks its sentence with a newline and a tab; the quote with two spaces and a newline.
        var relevant = GoldUnits.Of(Gold(("q", "guide.md", "  Then run it  once\nto build the index. ")), Guide);

        relevant["q"].Should().BeEquivalentTo(new[] { "guide.md#Guide / Setup" });
        var (units, occurrences) = QuoteLocator.Find("question.\n\nOpen a hit", Texts);
        units.Should().Equal(new[] { 2 }, "the unit's two spaces and the quote's blank line are both one space");
        occurrences.Should().Be(1);
    }

    [Fact]
    public void AQuoteTheDocumentDoesNotHold_StopsTheEval_NamingTheQuestion()
    {
        var map = () => GoldUnits.Of(Gold(("found", "guide.md", "Read this first."), ("lost", "guide.md", "Install the tool twice.")), Guide);

        map.Should().Throw<EvalStoppedException>()
            .Which.Message.Should().Be("question 'lost': guide.md does not hold the quote \"Install the tool twice.\"");
    }

    [Fact]
    public void AQuoteTheDocumentHoldsTwice_StopsTheEval_SayingHowOften()
    {
        // Setup reads "the tool" and "the index"; quoting more of either names one place.
        var map = () => GoldUnits.Of(Gold(("twice", "guide.md", "the")), Guide);

        map.Should().Throw<EvalStoppedException>()
            .Which.Message.Should().Be("question 'twice': guide.md holds the quote \"the\" 2 times; quote enough of it to name one place");
        var (units, occurrences) = QuoteLocator.Find("the index", Texts);
        units.Should().Equal(1);
        occurrences.Should().Be(1);
    }

    [Fact]
    public void ADocumentTheCorpusDoesNotHold_StopsTheEval_NamingTheQuestion()
    {
        var map = () => GoldUnits.Of(Gold(("elsewhere", "docs/guide.md", "Read this first.")), Guide);

        map.Should().Throw<EvalStoppedException>()
            .Which.Message.Should().Be("question 'elsewhere': the corpus holds no document 'docs/guide.md'");
    }

    [Fact]
    public void Gold_IsReadFieldByField_AndAVariantOfAnUnknownKindIsRefused()
    {
        var gold = GoldSet.Parse(JsonNode.Parse("""
            { "questions": [ { "id": "q1", "question": "Where is it?",
              "variants": [ { "kind": "reworded", "text": "Where can I find it?" }, { "kind": "misspelled", "text": "wher is it" } ],
              "answers": [ { "document": "a.md", "quote": "It is here." } ] } ] }
            """), "gold.json");

        gold.Questions.Should().ContainSingle();
        gold.Questions[0].Id.Should().Be("q1");
        gold.Questions[0].Text.Should().Be("Where is it?");
        gold.Questions[0].Variants.Should().Equal(new GoldVariant("reworded", "Where can I find it?"), new GoldVariant("misspelled", "wher is it"));
        gold.Questions[0].Answers.Should().Equal(new GoldAnswer("a.md", "It is here."));

        var unknownKind = () => GoldSet.Parse(JsonNode.Parse("""
            { "questions": [ { "id": "q1", "question": "Where?", "variants": [ { "kind": "translated", "text": "Wo?" } ],
              "answers": [ { "document": "a.md", "quote": "Here." } ] } ] }
            """), "gold.json");
        unknownKind.Should().Throw<EvalStoppedException>()
            .Which.Message.Should().Be("gold.json: question 'q1', variant 1: kind 'translated' is not one of reworded, misspelled");

        var noAnswers = () => GoldSet.Parse(JsonNode.Parse("""{ "questions": [ { "id": "q1", "question": "Where?", "answers": [] } ] }"""), "gold.json");
        noAnswers.Should().Throw<EvalStoppedException>().Which.Message.Should().Be("gold.json: question 'q1' has no \"answers\" array with an answer in it");

        var sameId = () => GoldSet.Parse(JsonNode.Parse("""
            { "questions": [ { "id": "q1", "question": "A?", "answers": [ { "document": "a.md", "quote": "A." } ] },
                             { "id": "q1", "question": "B?", "answers": [ { "document": "a.md", "quote": "B." } ] } ] }
            """), "gold.json");
        sameId.Should().Throw<EvalStoppedException>().Which.Message.Should().Be("gold.json: question id 'q1' is used twice");
    }
}
