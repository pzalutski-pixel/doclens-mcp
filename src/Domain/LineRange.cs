namespace DocLensMcp.Domain;

/// <summary>
/// The first and last line, counted from 1, that some text occupies in its file as written, before any
/// normalization: the lines an editor shows for it.
/// </summary>
internal sealed record LineRange(int First, int Last);
