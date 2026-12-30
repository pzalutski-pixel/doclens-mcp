using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A search says how good its evidence is: that nothing but meaning found its passages, and which words of the question no
/// document holds, with what each was read as. It says only what the index knows: a word held in another form is held, a
/// word every question is made of is not worth naming, and of a script written without spaces it knows no words. The
/// topic embedder ranks every piece for any question, as a model does.
/// </summary>
public sealed class SearchNotesTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public SearchNotesTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
        _corpus.WriteSource("policies/access.md", "# Access\n\nContractors may not use the staging environment.\n\n## Review\n\nPolicies are reviewed yearly.\n");
        _corpus.WriteSource("notes/setup.md", "# Setup\n\nThe configuration lives in one file. 合同工可以使用预发布环境。\n");
    }

    public void Dispose() => _corpus.Dispose();

    private const string OnlyByMeaning =
        "nothing in the corpus holds any of the words searched for: these passages are only the nearest in meaning, and may be unrelated";

    private async Task<(List<string> Notes, JToken Data)> AskAsync(string question, SearchWeights? weights = null, IEmbedder? embedder = null)
    {
        using var tools = await VectorSearchTests.LoadedAsync(_corpus, weights ?? SearchWeights.Default, embedder ?? new TopicEmbedder());
        var data = (await VectorSearchTests.SearchAsync(tools, question))["data"]!;
        return (data["notes"]?.Values<string>().Select(n => n!).ToList() ?? new List<string>(), data);
    }

    [Fact]
    public async Task PassagesFoundByMeaningAlone_AreSaidToBeOnlyTheNearest()
    {
        var (notes, data) = await AskAsync("volcanic eruptions near Reykjavik");

        notes.Should().Equal(OnlyByMeaning);
        data["passages"]!.Should().HaveCount(3).And.OnlyContain(p => p["found"]!.Single().Value<string>() == "meaning");
    }

    /// <summary>
    /// A misspelled word is named with the word the documents write in its place, whichever form they write; one nothing is
    /// near alone; and a word that only begins others with the one it was matched to.
    /// </summary>
    [Theory]
    [InlineData("may contracters use staging", "no document in the corpus holds the word 'contracters' (read as 'contractors')")]
    [InlineData("staging enviroment", "no document in the corpus holds the word 'enviroment' (read as 'environment')")]
    [InlineData("staging config", "no document in the corpus holds the word 'config' (read as 'configuration')")]
    [InlineData("staging on Kubernetes, and enviroment", "no document in the corpus holds the word 'kubernetes' or 'enviroment' (read as 'environment')")]
    public async Task AWordNoDocumentHolds_IsNamed_WithWhatItWasReadAs(string question, string note)
    {
        (await AskAsync(question)).Notes.Should().Equal(note);
    }

    /// <summary>"policy", "review" and "reviewing" are held as "policies" and "reviewed"; the rest are words any question is made of.</summary>
    [Theory]
    [InlineData("staging policy reviewing")]
    [InlineData("Which contractors shouldn't have been using it, and why doesn't the policy review that?")]
    public async Task AWordHeldInAnotherForm_AndACommonWord_AreNotNamed(string question)
    {
        (await AskAsync(question)).Notes.Where(n => n.Contains("holds", StringComparison.Ordinal)).Should().BeEmpty();
    }

    [Fact]
    public async Task AtMostFiveWordsAreNamed_AndTheRestCounted()
    {
        (await AskAsync("staging kubernetes graphql terraform zeppelin wombat quokka umbrella")).Notes.Should().Equal(
            "no document in the corpus holds the word 'kubernetes', 'graphql', 'terraform', 'zeppelin', 'wombat' or 2 more of the question's words");
    }

    /// <summary>
    /// A question in Chinese or Japanese is one run of letters no document repeats whole, though the documents may hold its
    /// words, so nothing is said of them, whether meaning finds passages or nothing does; a Latin word beside it is still told.
    /// </summary>
    [Fact]
    public async Task AQuestionWrittenWithoutSpaces_IsToldNothingOfItsWords()
    {
        (await AskAsync("合同工可以使用吗")).Notes.Should().BeEmpty();
        (await AskAsync("契約社員はステージング環境を使えますか")).Notes.Should().BeEmpty();
        (await AskAsync("合同工可以使用 kubernetes 吗")).Notes.Should().Equal("no document in the corpus holds the word 'kubernetes'");
        (await AskAsync("合同工可以使用吗", new SearchWeights(1, 1, 0))).Notes.Should().Equal("nothing matches the query");
    }

    /// <summary>With the word list off, no list looked for the question's words, so nothing is said of them.</summary>
    [Fact]
    public async Task WithoutTheWordSearch_NothingIsSaidOfTheWords()
    {
        (await AskAsync("volcanic eruptions", new SearchWeights(0, 0, 1))).Notes.Should().BeEmpty();
    }
}
