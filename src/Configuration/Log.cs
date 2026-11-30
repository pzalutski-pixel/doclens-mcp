using System.Text.RegularExpressions;

namespace DocLensMcp.Configuration;

/// <summary>
/// The five severities DOCLENS_LOG_LEVEL names, in order. The configured level
/// is a floor: a message below it is never written. The names are the wire
/// spellings, so <c>LogLevel.Information.ToString()</c> is what the setting says.
/// </summary>
internal enum LogLevel { Trace, Debug, Information, Warning, Error }

/// <summary>
/// Where doclens says what it did. It lives in Configuration, which every layer may depend on, not in
/// Protocol with the stderr writer, which none may. It is injected, never static, so a test reads exactly what one run
/// wrote and a component given no log writes nothing.
/// </summary>
internal interface ILog
{
    /// <summary>Whether a message at this severity would be written; a caller asks before building an expensive line.</summary>
    bool IsEnabled(LogLevel level);

    /// <summary>The level a protocol trace belongs at: off unless someone asked for it, and never on by default.</summary>
    void Debug(string message);

    void Info(string message);

    void Warn(string message);

    void Error(string message);
}

/// <summary>The log for everything that was given none: it writes nowhere, and says so when asked.</summary>
internal sealed class NullLog : ILog
{
    public static readonly NullLog Instance = new();

    private NullLog()
    {
    }

    public bool IsEnabled(LogLevel level) => false;

    public void Debug(string message)
    {
    }

    public void Info(string message)
    {
    }

    public void Warn(string message)
    {
    }

    public void Error(string message)
    {
    }
}

/// <summary>
/// Keeps credentials written into URLs, and whole requests, out of log lines. A corpus path or a message
/// can quote a URL such as <c>https://me:api-token@host/path</c>, and a JSON-RPC request line can be as long
/// as the arguments a client sends. Both rules apply where lines are written, so no call site has to decide.
/// </summary>
internal static class LogText
{
    /// <summary>How much of a request line is worth seeing: enough for the method and the id.</summary>
    internal const int MaxTracedLength = 200;

    // A message may quote text doclens did not write, so these patterns are time-bounded and cannot backtrack.
    private static readonly TimeSpan _matchTimeout = TimeSpan.FromSeconds(2);

    // scheme:// up to the last '@' before the path: RFC 3986 userinfo, never loggable. The run may hold '@'
    // because people paste "me@example.org:token@site", and stopping at the first would leave the token. It
    // cannot cross '/', whitespace or a quote, so a URL without credentials, or an address in prose, matches nothing.
    private static readonly Regex _userInfo = new(
        @"(?<scheme>[A-Za-z][A-Za-z0-9+.\-]*://)[^/\s""']*@", RegexOptions.NonBacktracking, _matchTimeout);

    // A credential in a query parameter, such as https://host/v1?api_key=…, which a failure message may quote
    // with the URL. The name is kept and the value redacted, so a log still says which parameter was in play.
    // The name must match the whole parameter, so ?keys=handbook survives.
    private const string SecretNames = "api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|token|secret|key|password|passwd|pwd";

    private static readonly Regex _secretQuery = new(
        @"(?<lead>[?&](?:" + SecretNames + @")=)[^&\s""']*", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, _matchTimeout);

    private static readonly Regex _secretName = new("^(?:" + SecretNames + ")$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, _matchTimeout);

    /// <summary>Whether a query parameter's name, as a URL writes it, says its value is a secret: the names <see cref="Redact"/> redacts.</summary>
    public static bool IsSecretParameter(string name) => _secretName.IsMatch(Uri.UnescapeDataString(name));

    /// <summary>
    /// The text with every credential a URL can carry replaced: the userinfo before the host, and the value
    /// of a secret-named query parameter; the scheme, host, path and other parameters stay readable. It cannot
    /// catch a credential in prose, such as a header pasted into an exception message, so no code may put one there.
    /// </summary>
    public static string Redact(string text)
    {
        var redacted = text.Contains('@', StringComparison.Ordinal) ? _userInfo.Replace(text, "${scheme}***@") : text;
        return redacted.Contains('=', StringComparison.Ordinal) ? _secretQuery.Replace(redacted, "${lead}***") : redacted;
    }

    /// <summary>Redacted, and cut to <paramref name="max"/> characters with the original length stated.</summary>
    public static string Trace(string text, int max = MaxTracedLength)
    {
        var safe = Redact(text);
        return safe.Length <= max ? safe : string.Concat(safe.AsSpan(0, max), $" ... ({safe.Length} chars)");
    }

    /// <summary>
    /// How much of a stated problem is kept: the name or message it quotes can be any length, and every
    /// answer and log line that states the problem carries it.
    /// </summary>
    internal const int MaxProblemLength = 300;

    /// <summary>A problem's words cut to <see cref="MaxProblemLength"/> characters, with how long they were stated.</summary>
    public static string Clip(string text) =>
        text.Length <= MaxProblemLength ? text : string.Concat(text.AsSpan(0, MaxProblemLength), $" ... ({text.Length} chars)");
}
