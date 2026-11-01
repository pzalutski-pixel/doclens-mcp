using FluentAssertions;

namespace DocLensMcp.Tests;

// The model settings, read through DocLensConfig.Read from a dictionary so no test touches the process
// environment. A value doclens cannot use falls back to its default, or to the nearest value it can use,
// with one warning that quotes it.
public sealed class ModelSettingsTests
{
    private static DocLensConfig Read(params (string Name, string Value)[] settings)
    {
        var values = settings.ToDictionary(s => s.Name, s => s.Value, StringComparer.Ordinal);
        return DocLensConfig.Read(name => values.GetValueOrDefault(name));
    }

    [Fact]
    public void Unset_TheModelsAreTheLocalDefaults_AndRerankingIsOff()
    {
        var config = Read();

        config.Embeddings.Should().Be(EmbeddingsMode.Local);
        config.EmbedProfile.Should().BeSameAs(ModelProfiles.BgeSmall);
        config.EmbedModel.Should().BeNull();
        config.EmbedEndpoint.Should().BeNull();
        config.EmbedApiKey.Should().BeNull();
        config.Rerank.Should().Be(RerankMode.Off);
        config.RerankProfile.Should().BeSameAs(ModelProfiles.JinaRerankerTiny);
        config.ModelDir.Should().BeNull();
        config.EmbedThreads.Should().Be(Math.Clamp(Environment.ProcessorCount / 2, 1, 8));
        config.ConfigWarnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("local", "Local")]
    [InlineData(" Endpoint ", "Endpoint")]
    [InlineData("OFF", "Off")]
    public void DoclensEmbeddings_TakesItsThreeWords_WithoutCase(string configured, string expected)
    {
        var config = Read(("DOCLENS_EMBEDDINGS", configured));

        config.Embeddings.ToString().Should().Be(expected);
        config.ConfigWarnings.Should().BeEmpty();
    }

    [Fact]
    public void AWordTheModelSettingsDoNotTake_IsTheirDefault_AndSaidToBe()
    {
        var config = Read(("DOCLENS_EMBEDDINGS", "onnx"), ("DOCLENS_RERANK", "on"));

        config.Embeddings.Should().Be(EmbeddingsMode.Local);
        config.Rerank.Should().Be(RerankMode.Off);
        config.ConfigWarnings.Should().Equal(
            "DOCLENS_EMBEDDINGS='onnx' is not one of local, endpoint, off; using local",
            "DOCLENS_RERANK='on' is not one of off, local; using off");
    }

    [Fact]
    public void ALocalModel_IsAProfileByName_AndAnUnknownNameIsTheDefault()
    {
        Read(("DOCLENS_EMBED_MODEL", "Nomic-Embed-Text-v1.5")).EmbedProfile.Should().BeSameAs(ModelProfiles.NomicEmbed);
        Read(("DOCLENS_RERANK", "local"), ("DOCLENS_RERANK_MODEL", "bge-reranker-v2-m3")).RerankProfile
            .Should().BeSameAs(ModelProfiles.BgeRerankerM3);

        var unknown = Read(("DOCLENS_EMBED_MODEL", "all-MiniLM-L6-v2"), ("DOCLENS_RERANK_MODEL", "bge-small-en-v1.5"));
        unknown.EmbedProfile.Should().BeSameAs(ModelProfiles.BgeSmall);
        unknown.RerankProfile.Should().BeSameAs(ModelProfiles.JinaRerankerTiny, "an embedding model is no reranker");
        unknown.ConfigWarnings.Should().Equal(
            "DOCLENS_EMBED_MODEL='all-MiniLM-L6-v2' is not one of bge-small-en-v1.5, nomic-embed-text-v1.5, bge-m3; using bge-small-en-v1.5",
            "DOCLENS_RERANK_MODEL='bge-small-en-v1.5' is not one of jina-reranker-v1-tiny-en, bge-reranker-v2-m3; using jina-reranker-v1-tiny-en");
    }

    /// <summary>For an endpoint, DOCLENS_EMBED_MODEL is the endpoint's model, which doclens cannot know, so any name is kept.</summary>
    [Fact]
    public void ForAnEndpoint_TheModelIsTheEndpointsName_AndNoProfileWarning()
    {
        var config = Read(("DOCLENS_EMBEDDINGS", "endpoint"), ("DOCLENS_EMBED_MODEL", "nomic-embed-text:latest"),
            ("DOCLENS_EMBED_ENDPOINT", "http://localhost:11434"), ("DOCLENS_EMBED_API_KEY", "sk-key"));

        config.EmbedModel.Should().Be("nomic-embed-text:latest");
        config.EmbedEndpoint.Should().Be("http://localhost:11434");
        config.EmbedApiKey.Should().Be("sk-key");
        config.ConfigWarnings.Should().BeEmpty();
    }

    [Fact]
    public void TheThreadCap_IsAPositiveCount_AtMostTheProcessorsHere()
    {
        Read(("DOCLENS_EMBED_THREADS", "1")).EmbedThreads.Should().Be(1);

        var many = Read(("DOCLENS_EMBED_THREADS", "100000"));
        many.EmbedThreads.Should().Be(Environment.ProcessorCount);
        many.ConfigWarnings.Should().Equal(
            $"DOCLENS_EMBED_THREADS='100000' is more than the {Environment.ProcessorCount} processors here; using {Environment.ProcessorCount}");

        var none = Read(("DOCLENS_EMBED_THREADS", "all"));
        none.EmbedThreads.Should().Be(DocLensConfig.DefaultEmbedThreads);
        none.ConfigWarnings.Should().Equal($"DOCLENS_EMBED_THREADS='all' is not a number; using {DocLensConfig.DefaultEmbedThreads}");
    }

    [Fact]
    public void TheModelFolder_IsKeptAsWritten()
    {
        Read(("DOCLENS_MODEL_DIR", "/opt/models")).ModelDir.Should().Be("/opt/models");
    }

    /// <summary>A model setting's warning is a configuration warning like any other: it qualifies no corpus answer.</summary>
    [Fact]
    public void AModelWarning_IsNoCorpusShapingWarning()
    {
        Read(("DOCLENS_EMBEDDINGS", "onnx")).CorpusConfigWarnings.Should().BeEmpty();
    }
}
