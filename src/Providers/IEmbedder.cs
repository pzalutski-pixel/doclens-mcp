namespace DocLensMcp.Providers;

/// <summary>
/// A model that turns text into vectors, in two roles: a question is embedded as a query and a passage as a
/// document, each behind the model's own prompt for it. Vectors come back L2-normalized, so a dot product is a
/// cosine. Input longer than the model reads is cut to what it reads, never refused.
/// </summary>
internal interface IEmbedder
{
    /// <summary>The model's name: a profile's, or the endpoint's model.</summary>
    string Name { get; }

    /// <summary>What every vector this embedder makes is kept under; vectors under another identity never meet these.</summary>
    string Identity { get; }

    /// <summary>
    /// The question's vector, or null when the model gave nothing usable for it, such as a zero vector, which has no
    /// direction. A question is never queued behind documents being embedded.
    /// </summary>
    Task<float[]?> EmbedQueryAsync(string question, CancellationToken cancellationToken);

    /// <summary>One vector per text, in order, each null when the model gave nothing usable for it.</summary>
    Task<float[]?[]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken);

    /// <summary>
    /// The model's own token count, loading the model if it is not loaded yet, or null when the embedder has no
    /// tokenizer doclens can read, as an endpoint has none.
    /// </summary>
    Task<IModelTokenCounter?> TokenCounterAsync(CancellationToken cancellationToken);

    /// <summary>Where the model stands, for health_check: read from what is already known, never by loading or downloading.</summary>
    ModelReport Report();
}
