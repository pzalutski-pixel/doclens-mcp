using System.Net;

namespace DocLensMcp.Providers;

/// <summary>
/// A non-success answer: its message holds the endpoint, the status and the start of the body, and it
/// carries the status.
/// </summary>
internal sealed class ErrorAnswerException : HttpRequestException
{
    public ErrorAnswerException(string message, HttpStatusCode status) : base(message, null, status)
    {
    }
}
