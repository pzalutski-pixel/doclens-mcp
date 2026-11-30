namespace DocLensMcp.Eval;

/// <summary>
/// Why an eval stopped before it could score: gold that does not parse or does not match its corpus, a
/// fixture or baseline that cannot be read, a corpus that would not load, or a search that failed. The
/// command reports the message and exits with 2.
/// </summary>
internal sealed class EvalStoppedException : Exception
{
    public EvalStoppedException(string message, Exception? inner = null) : base(message, inner) { }
}
