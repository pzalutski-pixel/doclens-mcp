namespace DocLensMcp.Application.Queries;

/// <summary>The date an answer gives a document's text: when its source says the version read was made.</summary>
internal static class SourceDate
{
    /// <summary>The source's signal time as stored, or null when the source gave none.</summary>
    public static string? Of(string signalTime) => signalTime.Length == 0 ? null : signalTime;
}
