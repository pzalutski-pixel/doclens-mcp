namespace DocLensMcp.Contracts;

/// <summary>Structured tool error with a recovery hint for the calling agent.</summary>
internal sealed record DocLensError
{
    public string Code { get; init; } = ErrorCodes.InternalError;
    public string Message { get; init; } = "";
    public string? Hint { get; init; }
    public object? Context { get; init; }
}

/// <summary>
/// The headings a source does have, returned when a heading did not resolve: the first
/// DOCLENS_MAX_RESULTS of them, and how many there are.
/// </summary>
internal sealed record HeadingsContext([property: Identifier] IReadOnlyList<string> Headings, int HeadingsTotal)
{
    public static HeadingsContext Of(IReadOnlyList<string> headings, int cap) => new(headings.Take(cap).ToList(), headings.Count);
}

/// <summary>
/// The ids the corpus holds that are closest to one it does not, closest first, returned when a document or a path did not
/// resolve.
/// </summary>
internal sealed record ClosestContext([property: Identifier] IReadOnlyList<string> Closest);
