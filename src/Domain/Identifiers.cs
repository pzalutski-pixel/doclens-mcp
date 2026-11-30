namespace DocLensMcp.Domain;

/// <summary>
/// Length bounds on identifiers: headings and source ids. A caller passes
/// them back, so answers carry them whole; each is refused with a reason where it enters, never cut on the wire.
/// </summary>
internal static class Identifiers
{
    /// <summary>The most characters one identifier, or one heading of a heading path, may be.</summary>
    public const int MaxLength = QuotedText.Max;

    /// <summary>The most headings one heading path may nest.</summary>
    public const int MaxHeadingDepth = 20;

    /// <summary>
    /// The most characters a source id (a path under the corpus) may be. The
    /// listing leaves out, with a warning, any document whose id is longer.
    /// </summary>
    public const int MaxSourceIdLength = 1024;

    /// <summary>How much of a refused source id its warning names.</summary>
    private const int NamedSourceIdLength = 100;

    /// <summary>The listing's warning for a source id past <see cref="MaxSourceIdLength"/>, naming its first characters; null for one within it.</summary>
    public static string? SourceIdRefusal(string id) => id.Length <= MaxSourceIdLength
        ? null
        : $"{QuotedText.Of(id, NamedSourceIdLength)}: a source id of {id.Length} characters is over the {MaxSourceIdLength}-character limit, skipped";
}
