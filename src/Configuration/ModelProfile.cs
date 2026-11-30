using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DocLensMcp.Configuration;

/// <summary>What a model is for: embedding text, or scoring how well a passage answers a question.</summary>
internal enum ModelKind { Embedding, Reranker }

/// <summary>
/// How a model turns the states of its tokens into its answer: their mean, the first token's (CLS), the last
/// token's, or one relevance score for a question and passage read together (rank).
/// </summary>
internal enum ModelPooling { Mean, Cls, Last, Rank }

/// <summary>
/// One model as doclens runs it: its file, at a fixed commit of the Hugging Face repository that publishes it and
/// checked against <see cref="Sha256"/>, and how text is put to it. A query is embedded behind
/// <see cref="QueryPrompt"/> and a document behind <see cref="DocumentPrompt"/>; an input past
/// <see cref="TokenLimit"/> tokens of the model's own tokenizer, prompt included, is cut to it. A reranker has no
/// prompts and one dimension, its score. Changing the model is changing the profile.
/// </summary>
internal sealed record ModelProfile(
    string Name,
    ModelKind Kind,
    string Licence,
    string Url,
    string Sha256,
    long Bytes,
    string QueryPrompt,
    string DocumentPrompt,
    ModelPooling Pooling,
    int TokenLimit,
    int Dimensions)
{
    /// <summary>The file's name, as its repository publishes it and as DOCLENS_MODEL_DIR holds it.</summary>
    public string FileName => Url[(Url.LastIndexOf('/') + 1)..];

    /// <summary>
    /// What a vector this profile made is kept under: the SHA-256 of the file's hash, both prompts, the pooling and
    /// the dimensions, each prompt written with its length so no two profiles read alike. The name, the URL and the
    /// token limit are not in it: the same file and prompts make the same vectors wherever they came from.
    /// </summary>
    public string Identity
    {
        get
        {
            var described = string.Create(CultureInfo.InvariantCulture,
                $"{Sha256}\n{QueryPrompt.Length}:{QueryPrompt}\n{DocumentPrompt.Length}:{DocumentPrompt}\n{Pooling}\n{Dimensions}");
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(described)));
        }
    }
}

/// <summary>
/// The models doclens knows by name, each pinned to the commit of its repository that published the file and to
/// the file's SHA-256. DOCLENS_EMBED_MODEL and DOCLENS_RERANK_MODEL choose among them by name.
/// </summary>
internal static class ModelProfiles
{
    public static ModelProfile BgeSmall { get; } = new("bge-small-en-v1.5", ModelKind.Embedding, "MIT",
        Pinned("CompendiumLabs/bge-small-en-v1.5-gguf", "d32f8c040ea3b516330eeb75b72bcc2d3a780ab7", "bge-small-en-v1.5-f16.gguf"),
        "f0b2fef971e8366438bfd2d9aefea1b0115919389448806d290237f638bae999", 67_308_128,
        "Represent this sentence for searching relevant passages: ", "", ModelPooling.Cls, 512, 384);

    public static ModelProfile NomicEmbed { get; } = new("nomic-embed-text-v1.5", ModelKind.Embedding, "Apache-2.0",
        Pinned("nomic-ai/nomic-embed-text-v1.5-GGUF", "0188c9bf409793f810680a5a431e7b899c46104c", "nomic-embed-text-v1.5.Q8_0.gguf"),
        "3e24342164b3d94991ba9692fdc0dd08e3fd7362e0aacc396a9a5c54a544c3b7", 146_146_432,
        "search_query: ", "search_document: ", ModelPooling.Mean, 2048, 768);

    /// <summary>A multilingual model: a question in one language finds passages in another. It takes no prompts.</summary>
    public static ModelProfile BgeM3 { get; } = new("bge-m3", ModelKind.Embedding, "MIT",
        Pinned("ggml-org/bge-m3-Q8_0-GGUF", "9eba04c5d75ba5a1595e45de734d36bef4e5cb98", "bge-m3-q8_0.gguf"),
        "aa473d51f451a22f0fcf39ba3330c14bed38a385712b1113440f69df4047a173", 634_553_760,
        "", "", ModelPooling.Cls, 8192, 1024);

    public static ModelProfile JinaRerankerTiny { get; } = new("jina-reranker-v1-tiny-en", ModelKind.Reranker, "Apache-2.0",
        Pinned("gpustack/jina-reranker-v1-tiny-en-GGUF", "34fdafe5a08b64246bcbfdbf0b8a23f818baf8e3", "jina-reranker-v1-tiny-en-FP16.gguf"),
        "ad9f450c1053a431e2e3746d1f9f7768fb9183cf0796e046983a3449dca093c2", 67_504_480,
        "", "", ModelPooling.Rank, 1024, 1);

    public static ModelProfile BgeRerankerM3 { get; } = new("bge-reranker-v2-m3", ModelKind.Reranker, "Apache-2.0",
        Pinned("gpustack/bge-reranker-v2-m3-GGUF", "3093af03b1a635e67b084b1d8c03c5f5e020fd05", "bge-reranker-v2-m3-Q8_0.gguf"),
        "a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3", 635_676_416,
        "", "", ModelPooling.Rank, 1024, 1);

    /// <summary>Every profile, embedding models first, each kind's default first.</summary>
    public static IReadOnlyList<ModelProfile> All { get; } = new[] { BgeSmall, NomicEmbed, BgeM3, JinaRerankerTiny, BgeRerankerM3 };

    /// <summary>The profile of a kind used when nothing names one: the smallest.</summary>
    public static ModelProfile DefaultOf(ModelKind kind) => kind == ModelKind.Embedding ? BgeSmall : JinaRerankerTiny;

    /// <summary>The profiles of one kind, in <see cref="All"/>'s order.</summary>
    public static IEnumerable<ModelProfile> OfKind(ModelKind kind) => All.Where(p => p.Kind == kind);

    /// <summary>The profile of that kind with that name, matched without case, or null.</summary>
    public static ModelProfile? Named(ModelKind kind, string name) =>
        OfKind(kind).FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>A file at one commit of a Hugging Face repository: the URL names the same file whatever the repository publishes after it.</summary>
    private static string Pinned(string repository, string commit, string file) =>
        $"https://huggingface.co/{repository}/resolve/{commit}/{file}";
}
