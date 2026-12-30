namespace DocLensMcp.Storage;

/// <summary>
/// Everything that decides what an index holds: the build of doclens that reads the documents, how it cuts their pieces, the
/// corpus's real folder, and the settings that say which of its files are documents. The index's file is named by a tag of
/// it all and stamped with it, so servers that would fill an index alike share one, and any others each keep their own.
/// </summary>
internal sealed record IndexIdentity(string Build, string Cut, string Folder, string Listing)
{
    /// <summary>What an index of this identity is stamped with.</summary>
    public string Stamp => string.Join('\n', Build, Cut, Folder, Listing);

    /// <summary>The name of the index's file in its corpus's folder.</summary>
    public string FileName => $"{DataDirectory.IndexStem}{DataDirectory.Tag(Stamp)}.db";
}
