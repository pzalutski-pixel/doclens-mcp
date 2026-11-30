namespace DocLensMcp.Providers;

/// <summary>
/// How many tokens a text is to one model, counted by that model's own tokenizer with the special tokens it adds
/// around every input: what a piece is sized in, so a piece the model reads is never cut.
/// </summary>
internal interface IModelTokenCounter
{
    /// <summary>The most tokens the model reads at once, prompt included.</summary>
    int TokenLimit { get; }

    int Count(ReadOnlySpan<char> text);
}
