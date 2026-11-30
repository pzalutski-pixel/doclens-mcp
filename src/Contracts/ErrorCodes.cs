namespace DocLensMcp.Contracts;

/// <summary>Error codes shared by every tool. Locked by tests; add, never rename.</summary>
internal static class ErrorCodes
{
    public const string CorpusNotLoaded = "CORPUS_NOT_LOADED";
    public const string CorpusPathNotFound = "CORPUS_PATH_NOT_FOUND";
    public const string VerificationFailed = "VERIFICATION_FAILED";
    public const string SourceNotFound = "SOURCE_NOT_FOUND";
    public const string UnitNotFound = "UNIT_NOT_FOUND";
    public const string InvalidParameter = "INVALID_PARAMETER";
    public const string InternalError = "INTERNAL_ERROR";
    public const string Timeout = "TIMEOUT";
    public const string IndexLocked = "INDEX_LOCKED";
}
