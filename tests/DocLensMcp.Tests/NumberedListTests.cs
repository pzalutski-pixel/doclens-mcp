using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// The numbered fixture: a specification whose rulings are a long numbered list under one heading, and a table of memory
/// functions under a heading that says "Standard library design". Asked about the ruling on a behavior named like a
/// stdlib one in words that name the standard library, search answers with that ruling first, a piece of its own and
/// labelled by its number and first sentence, ahead of the table its heading's words would lift; the map names each
/// piece of the rulings by its label.
/// </summary>
public sealed class NumberedListTests : IDisposable
{
    private const string Rulings = "Language specification / 2 Rulings";

    private const string Question = "A behavior named like a standard library one: does the search order or the pin decide?";

    private const string Label = "35. A behavior named like a stdlib one.";

    private readonly TestCorpus _corpus = TestCorpus.Copy("numbered");

    public void Dispose() => _corpus.Dispose();

    /// <summary>The heading path in a found piece's key, between its # and its position.</summary>
    private static string HeadingOf(JToken found) => SourceKey.Parse(found["key"]!.Value<string>()!).HeadingPath!;

    [Fact]
    public async Task TheRulingAskedAbout_IsTheFirstPassage_AndCarriesItsLabel()
    {
        using var tools = await _corpus.LoadedAsync();
        var data = TestCorpus.Data(await tools.SearchAsync(Question, null, null, CancellationToken.None));

        var first = data["passages"]![0]!;
        HeadingOf(first).Should().Be(Rulings);
        first["label"]!.Value<string>().Should().Be(Label);
        first["text"]!.Value<string>().Should().StartWith(Label).And.EndWith("until the pin does.", "the ruling is its piece, whole");
        var table = data["passages"]!.Concat(data["pointers"]!).Select(HeadingOf).ToList()
            .FindIndex(h => h.EndsWith("3.9 mem", StringComparison.Ordinal));
        table.Should().NotBe(0, "the table matches the question's words mostly by its heading");
    }

    [Fact]
    public async Task APieceOfNoNumberedItem_CarriesNoLabel()
    {
        using var tools = await _corpus.LoadedAsync();
        var data = TestCorpus.Data(await tools.SearchAsync("modules manifest visible", null, null, CancellationToken.None));

        var overview = data["passages"]!.First(p => HeadingOf(p) == "Language specification / 1 Overview");
        overview["label"].Should().BeNull("an answer leaves out the label of a piece that has none");
    }

    [Fact]
    public async Task TheDocumentsOwnMap_NamesEachPieceOfTheRulingsByItsLabel()
    {
        using var tools = await _corpus.LoadedAsync();
        var source = TestCorpus.Data(await tools.MapAsync(CancellationToken.None))["documents"]!.Single()["source"]!.Value<string>();
        var data = TestCorpus.Data(await tools.MapAsync(CancellationToken.None, path: source));

        var headings = data["documents"]!.Single()["headings"]!.ToList();
        var rulings = headings.Single(h => h["heading"]!.Value<string>() == Rulings);
        var items = rulings["items"]!.Select(i => (Position: i["position"]!.Value<int>(), Label: i["label"]!.Value<string>())).ToList();
        items.Select(i => i.Position).Should().Equal(Enumerable.Range(1, rulings["pieces"]!.Value<int>()),
            "every piece of the section holds a ruling, the first with the sentence before the list");
        items.Should().ContainSingle(i => i.Label == Label, "the ruling is a piece of its own");
        items[0].Label.Should().StartWith("1–", "the first piece holds the first rulings, short enough to be joined");
        headings.Single(h => h["heading"]!.Value<string>() == "Language specification / 1 Overview")["items"]
            .Should().BeNull("a section that holds no numbered item lists none");
    }
}
