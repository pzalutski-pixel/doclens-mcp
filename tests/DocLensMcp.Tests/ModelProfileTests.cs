using System.Text.RegularExpressions;
using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// A model is its profile: a file pinned to one commit of the Hugging Face repository that publishes it, checked
/// against its SHA-256, and the prompts, pooling, token limit and dimensions it is run with. The identity vectors are
/// kept under is the file's hash, the prompts, the pooling and the dimensions, and nothing else.
/// </summary>
public sealed class ModelProfileTests
{
    public static TheoryData<string> Names => new(ModelProfiles.All.Select(p => p.Name));

    /// <summary>Every URL names a file at a fixed commit, never a branch, so the bytes behind it never change.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void EveryProfile_IsPinnedToACommit_AndCheckedByItsHash(string name)
    {
        var profile = ModelProfiles.All.Single(p => p.Name == name);

        profile.Url.Should().MatchRegex(@"^https://huggingface\.co/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/resolve/[0-9a-f]{40}/[A-Za-z0-9_.-]+\.gguf$");
        profile.Url.Should().EndWith("/" + profile.FileName);
        profile.Sha256.Should().MatchRegex("^[0-9a-f]{64}$");
        profile.Bytes.Should().BePositive();
        profile.TokenLimit.Should().BePositive();
        profile.Licence.Should().BeOneOf("MIT", "Apache-2.0");
        profile.Identity.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    /// <summary>The five built-in profiles with their files, hashes, prompts, pooling and dimensions; the smallest of each kind is its default.</summary>
    [Fact]
    public void TheBuiltInProfiles_AreTheMeasuredCandidates()
    {
        ModelProfiles.All.Select(p => (p.Name, p.Kind, p.FileName)).Should().Equal(
            ("bge-small-en-v1.5", ModelKind.Embedding, "bge-small-en-v1.5-f16.gguf"),
            ("nomic-embed-text-v1.5", ModelKind.Embedding, "nomic-embed-text-v1.5.Q8_0.gguf"),
            ("bge-m3", ModelKind.Embedding, "bge-m3-q8_0.gguf"),
            ("jina-reranker-v1-tiny-en", ModelKind.Reranker, "jina-reranker-v1-tiny-en-FP16.gguf"),
            ("bge-reranker-v2-m3", ModelKind.Reranker, "bge-reranker-v2-m3-Q8_0.gguf"));

        var bge = ModelProfiles.BgeSmall;
        bge.Sha256.Should().Be("f0b2fef971e8366438bfd2d9aefea1b0115919389448806d290237f638bae999");
        (bge.QueryPrompt, bge.DocumentPrompt, bge.Pooling, bge.TokenLimit, bge.Dimensions)
            .Should().Be(("Represent this sentence for searching relevant passages: ", "", ModelPooling.Cls, 512, 384));

        var nomic = ModelProfiles.NomicEmbed;
        nomic.Sha256.Should().Be("3e24342164b3d94991ba9692fdc0dd08e3fd7362e0aacc396a9a5c54a544c3b7");
        (nomic.QueryPrompt, nomic.DocumentPrompt, nomic.Pooling, nomic.TokenLimit, nomic.Dimensions)
            .Should().Be(("search_query: ", "search_document: ", ModelPooling.Mean, 2048, 768));

        var m3 = ModelProfiles.BgeM3;
        m3.Url.Should().Be("https://huggingface.co/ggml-org/bge-m3-Q8_0-GGUF/resolve/9eba04c5d75ba5a1595e45de734d36bef4e5cb98/bge-m3-q8_0.gguf");
        (m3.Sha256, m3.Bytes).Should().Be(("aa473d51f451a22f0fcf39ba3330c14bed38a385712b1113440f69df4047a173", 634_553_760L));
        (m3.QueryPrompt, m3.DocumentPrompt, m3.Pooling, m3.TokenLimit, m3.Dimensions)
            .Should().Be(("", "", ModelPooling.Cls, 8192, 1024));

        ModelProfiles.JinaRerankerTiny.Sha256.Should().Be("ad9f450c1053a431e2e3746d1f9f7768fb9183cf0796e046983a3449dca093c2");
        ModelProfiles.BgeRerankerM3.Sha256.Should().Be("a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3");
        ModelProfiles.OfKind(ModelKind.Reranker).Should().OnlyContain(p => p.Pooling == ModelPooling.Rank && p.Dimensions == 1
            && p.QueryPrompt.Length == 0 && p.DocumentPrompt.Length == 0);

        ModelProfiles.DefaultOf(ModelKind.Embedding).Should().BeSameAs(bge, "the smallest embedding model is the default");
        ModelProfiles.DefaultOf(ModelKind.Reranker).Should().BeSameAs(ModelProfiles.JinaRerankerTiny, "and the smallest reranker");
        ModelProfiles.All.Select(p => p.Identity).Should().OnlyHaveUniqueItems();
    }

    /// <summary>Changing any part of what makes a vector changes the identity it is kept under.</summary>
    [Fact]
    public void TheIdentity_ChangesWithTheFileThePromptsThePoolingAndTheDimensions()
    {
        var profile = ModelProfiles.BgeSmall;
        var changed = new[]
        {
            profile with { Sha256 = new string('0', 64) },
            profile with { QueryPrompt = "query: " },
            profile with { DocumentPrompt = "passage: " },
            profile with { Pooling = ModelPooling.Mean },
            profile with { Dimensions = 768 }
        };

        changed.Select(p => p.Identity).Should().NotContain(profile.Identity).And.OnlyHaveUniqueItems();
    }

    /// <summary>What does not change a vector does not change the identity: the name, where the file is fetched from, the licence, the size, the token limit.</summary>
    [Fact]
    public void TheIdentity_IsUnmovedByTheNameTheUrlTheLicenceTheSizeAndTheTokenLimit()
    {
        var profile = ModelProfiles.BgeSmall;

        (profile with
        {
            Name = "renamed",
            Url = "https://huggingface.co/mirror/copy/resolve/0123456789abcdef0123456789abcdef01234567/copy.gguf",
            Licence = "Apache-2.0",
            Bytes = 1,
            TokenLimit = 256
        }).Identity.Should().Be(profile.Identity);
    }

    /// <summary>Each prompt is written with its length, so moving text from one prompt to the other is a different identity.</summary>
    [Fact]
    public void TextMovedBetweenThePrompts_IsAnotherIdentity()
    {
        var profile = ModelProfiles.BgeSmall with { QueryPrompt = "a\n1:b", DocumentPrompt = "" };
        var moved = profile with { QueryPrompt = "a", DocumentPrompt = "b" };

        moved.Identity.Should().NotBe(profile.Identity);
    }

    [Fact]
    public void AProfile_IsFoundByNameWithoutCase_AmongItsOwnKindOnly()
    {
        ModelProfiles.Named(ModelKind.Embedding, " NOMIC-embed-text-v1.5 ").Should().BeSameAs(ModelProfiles.NomicEmbed);
        ModelProfiles.Named(ModelKind.Embedding, "jina-reranker-v1-tiny-en").Should().BeNull("a reranker is not an embedding model");
        ModelProfiles.Named(ModelKind.Reranker, "bge-reranker-v2-m3").Should().BeSameAs(ModelProfiles.BgeRerankerM3);
        ModelProfiles.Named(ModelKind.Reranker, "bge-small-en-v1.5").Should().BeNull();
    }

    /// <summary>The README names the profiles each model setting takes, and they are the built-in ones.</summary>
    [Fact]
    public void TheReadme_NamesEveryProfileTheSettingsTake()
    {
        var readme = File.ReadAllText(Path.Combine(TestCorpus.RepoRoot, "README.md"));
        foreach (var (setting, kind) in new[] { ("DOCLENS_EMBED_MODEL", ModelKind.Embedding), ("DOCLENS_RERANK_MODEL", ModelKind.Reranker) })
        {
            var row = Regex.Match(readme, $@"^\| `{setting}` \|(.*)$", RegexOptions.Multiline).Groups[1].Value;
            foreach (var profile in ModelProfiles.OfKind(kind))
                row.Should().Contain($"`{profile.Name}`", $"{setting} takes {profile.Name}");
        }
    }
}
