namespace DocLensMcp.Providers;

/// <summary>
/// A model file doclens cannot use: not on disk, refused by its SHA-256, being downloaded by another process, or
/// not to be downloaded because DOCLENS_MODEL_DIR is set. The message says which, and what to do about it.
/// </summary>
internal sealed class ModelUnavailableException : Exception
{
    public ModelUnavailableException(string message) : base(message)
    {
    }
}
