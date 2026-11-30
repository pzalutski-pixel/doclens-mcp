namespace DocLensMcp.Contracts;

/// <summary>A tool that needs a corpus was called while none is loaded: no load_corpus yet, and no startup load or a failed one.</summary>
internal sealed class CorpusNotLoadedException : InvalidOperationException
{
    public CorpusNotLoadedException() : base("No corpus is loaded") { }
}

/// <summary>
/// A sync could not verify the corpus against its sources (a connector I/O
/// failure, such as a listing it could not make, or a failed index write). The
/// call returns VERIFICATION_FAILED rather than an unverified answer.
/// </summary>
internal sealed class VerificationFailedException : Exception
{
    public VerificationFailedException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// A tool argument was missing or had the wrong type. The protocol layer turns
/// this into a JSON-RPC -32602 response; it never reaches the tool envelope.
/// </summary>
internal sealed class InvalidToolArgumentException : Exception
{
    public InvalidToolArgumentException(string message) : base(message) { }
}
