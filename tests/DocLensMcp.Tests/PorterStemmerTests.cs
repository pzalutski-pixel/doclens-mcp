using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Tests;

// The stemmer is only right while it stems as the index's tokenizer does, so it is checked against that tokenizer:
// SQLite's FTS5 with the tokenize clause the schema declares, over every word of the fixture corpora and words
// that reach each rule of every step.
public sealed class PorterStemmerTests
{
    private static readonly string[] _ruleWords =
    {
        "caresses", "ponies", "ties", "caress", "cats", "feed", "agreed", "plastered", "bled", "motoring", "sing",
        "conflated", "troubled", "sized", "hopping", "tanned", "falling", "hissing", "fizzed", "failing", "filing",
        "happy", "sky", "relational", "conditional", "rational", "valenci", "hesitanci", "digitizer", "conformabli",
        "radicalli", "differentli", "vileli", "analogousli", "vietnamization", "predication", "operator", "feudalism",
        "decisiveness", "hopefulness", "callousness", "formaliti", "sensitiviti", "sensibiliti", "analogy", "possibly",
        "triplicate", "formative", "formalize", "electriciti", "electrical", "hopeful", "goodness", "revival",
        "allowance", "inference", "airliner", "gyroscopic", "adjustable", "defensible", "irritant", "replacement",
        "adjustment", "dependent", "adoption", "homologou", "communism", "activate", "angulariti", "homologous",
        "effective", "bowdlerize", "probate", "rate", "cease", "controll", "roll", "universe", "university",
        "racks", "storing", "stored", "tuesdays", "eyes", "say", "aed", "aing", "ies", "abba", "yyy", "is", "a"
    };

    [Fact]
    public void EveryWordOfTheFixtures_StemsAsTheIndexStemsIt()
    {
        var words = FixtureWords().Concat(_ruleWords).Distinct(StringComparer.Ordinal).ToList();
        words.Count.Should().BeGreaterThan(400, "the fixtures hold several hundred distinct words besides the rule words");

        var index = IndexStems(words);

        words.Where(w => PorterStemmer.Stem(w) != index[w]).Select(w => $"{w}: index {index[w]}, stemmer {PorterStemmer.Stem(w)}")
            .Should().BeEmpty();
        index["university"].Should().Be("univers", "the steps run in turn: y to i, then iti dropped");
        index["possibly"].Should().Be("possibl");
    }

    [Theory]
    [InlineData("rack", "rack")]
    [InlineData("univers", "universe")]
    [InlineData("decis", "decise")]
    [InlineData("organ", "organ")]
    public void WordFor_IsAWordThatStemsToTheStem(string stem, string word)
    {
        PorterStemmer.WordFor(stem).Should().Be(word);
        PorterStemmer.Stem(word).Should().Be(stem);
    }

    /// <summary>Every lower-cased run of the letters a to z in the fixture corpora and the eval's own fixture.</summary>
    private static IEnumerable<string> FixtureWords()
    {
        var roots = new[]
        {
            TestCorpus.FixturesDir, Path.Combine(TestCorpus.RepoRoot, "examples"),
            Path.Combine(TestCorpus.RepoRoot, "tests", "DocLensMcp.Tests", "Eval", "tiny")
        };
        return roots.SelectMany(r => Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories))
            .Where(f => f.EndsWith(".md", StringComparison.Ordinal) || f.EndsWith(".txt", StringComparison.Ordinal)
                || f.EndsWith(".html", StringComparison.Ordinal))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f).ToLowerInvariant(), "[a-z]+").Select(m => m.Value));
    }

    /// <summary>The term SQLite's tokenizer, as the schema declares it, holds for each word, each word a row of its own.</summary>
    private static Dictionary<string, string> IndexStems(IReadOnlyList<string> words)
    {
        var tokenize = Regex.Match(CorpusSchema.Statements, "tokenize = '([^']+)'").Groups[1].Value;
        tokenize.Should().Be("porter unicode61 remove_diacritics 2");
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Run(connection, $"CREATE VIRTUAL TABLE w USING fts5(t, tokenize = '{tokenize}')");
        Run(connection, "CREATE VIRTUAL TABLE v USING fts5vocab(w, instance)");
        using (var tx = connection.BeginTransaction())
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO w(rowid, t) VALUES ($r, $t)";
            var rowid = insert.Parameters.Add("$r", SqliteType.Integer);
            var text = insert.Parameters.Add("$t", SqliteType.Text);
            for (var i = 0; i < words.Count; i++)
            {
                (rowid.Value, text.Value) = (i + 1, words[i]);
                insert.ExecuteNonQuery();
            }
            tx.Commit();
        }
        var stems = new Dictionary<string, string>(StringComparer.Ordinal);
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT doc, term FROM v";
        using var reader = read.ExecuteReader();
        while (reader.Read())
            stems[words[(int)reader.GetInt64(0) - 1]] = reader.GetString(1);
        return stems;
    }

    private static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
