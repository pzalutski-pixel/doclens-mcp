namespace DocLensMcp.Eval;

/// <summary>
/// What a run's pieces were: <paramref name="Cut"/>, how they were cut, as the index records it, and <paramref name="Model"/>,
/// the embedding model that made their vectors, or null when none did. Pieces cut another way are other pieces, so scores
/// compare only between runs of one setup.
/// </summary>
internal sealed record PieceSetup(string Cut, string? Model)
{
    public override string ToString() => Model == null ? $"{Cut}; no embedding model" : $"{Cut}; embedded by {Model}";
}
