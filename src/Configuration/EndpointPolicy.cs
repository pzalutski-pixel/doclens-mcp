namespace DocLensMcp.Configuration;

/// <summary>
/// How doclens keeps a URL it was given: a corpus path written as a URL names a site, never the credential
/// a user may have typed into it, so the credential is cut before the URL is stored or shown. And the rule an
/// endpoint doclens sends a credential to obeys: the embedding endpoint gets DOCLENS_EMBED_API_KEY as a bearer
/// token on every request, so plain http is allowed only to a loopback host, such as a local model server.
/// </summary>
internal static class EndpointPolicy
{
    /// <summary>Whether a host name names this machine and nothing else.</summary>
    public static bool IsLoopback(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "127.0.0.1", StringComparison.Ordinal)
        || string.Equals(host, "::1", StringComparison.Ordinal)
        || string.Equals(host, "[::1]", StringComparison.Ordinal);

    /// <summary>The stated reason this endpoint may not be used, or null when it may; the endpoint is quoted without its credentials.</summary>
    public static string? Problem(Uri endpoint, string settingName) =>
        endpoint.Scheme == Uri.UriSchemeHttps
        || (endpoint.Scheme == Uri.UriSchemeHttp && IsLoopback(endpoint.Host))
            ? null
            : $"{settingName} must use https: http sends the credential in the clear (got {LogText.Redact(endpoint.ToString())}). "
              + "Only localhost, 127.0.0.1 and ::1 may use http.";

    /// <summary>
    /// Throws when the endpoint would put a credential on the wire in the clear. The caller turns the message into a
    /// stated configuration problem; an endpoint doclens refuses is a setting somebody has to change.
    /// </summary>
    public static void RequireHttpsUnlessLoopback(Uri endpoint, string settingName)
    {
        if (Problem(endpoint, settingName) is { } problem)
            throw new ArgumentException(problem);
    }

    /// <summary>
    /// A URL as doclens stores and shows it: without the userinfo before its host or any query parameter
    /// <see cref="LogText"/> treats as secret, neither of which says which site it names. Both are cut
    /// from the string as written, never rebuilt from parsed parts, so a URL carrying neither comes back exactly as it came.
    /// </summary>
    public static string WithoutCredentials(string url)
    {
        var scheme = url.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0 || !Uri.TryCreate(url, UriKind.Absolute, out _))
            return url;
        // The authority ends where a path, a query or a fragment begins; a backslash begins a path as Uri reads an http URL.
        var host = scheme + 3;
        var authorityEnd = url.IndexOfAny(_authorityEnds, host);
        if (authorityEnd < 0)
            authorityEnd = url.Length;
        var fragment = url.IndexOf('#', authorityEnd);
        if (fragment < 0)
            fragment = url.Length;
        var query = url.IndexOf('?', authorityEnd, fragment - authorityEnd);
        // The userinfo runs to the authority's last '@': an address in it keeps its own.
        var authority = url[host..authorityEnd];
        var server = authority[(authority.LastIndexOf('@') + 1)..];
        return url[..host] + server + (query < 0 ? url[authorityEnd..fragment] : url[authorityEnd..query] + QueryWithoutSecrets(url[query..fragment]))
            + url[fragment..];
    }

    /// <summary>A query, its leading '?' included, without its secret-named parameters: as written when it has none, nothing when it has nothing else.</summary>
    private static string QueryWithoutSecrets(string query)
    {
        var parameters = query[1..].Split('&');
        var kept = parameters.Where(p => !LogText.IsSecretParameter(p.Split('=', 2)[0])).ToArray();
        if (kept.Length == parameters.Length)
            return query;
        return kept.Length == 0 ? "" : "?" + string.Join('&', kept);
    }

    /// <summary>What ends a URL's authority: a path, a query or a fragment.</summary>
    private static readonly char[] _authorityEnds = { '/', '\\', '?', '#' };
}
