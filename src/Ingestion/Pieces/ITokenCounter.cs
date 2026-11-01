namespace DocLensMcp.Ingestion;

/// <summary>
/// How many tokens a text costs: what a piece is sized in. The embedding model's tokenizer answers it
/// when a local model reads the pieces; otherwise <see cref="ApproximateTokenCounter"/> does.
/// </summary>
internal interface ITokenCounter
{
    int Count(ReadOnlySpan<char> text);
}

/// <summary>
/// A token count with no tokenizer behind it: one token for every four characters, rounded up, the usual
/// rule of thumb for English prose under a subword tokenizer.
/// </summary>
internal sealed class ApproximateTokenCounter : ITokenCounter
{
    public int Count(ReadOnlySpan<char> text) => (text.Length + 3) / 4;
}
