namespace DocLensMcp.Providers;

/// <summary>
/// A configured provider gave nothing doclens can use: an endpoint's answer with no body, a body that is not the
/// promised JSON or JSON that says nothing usable, or a local model that did not load or gave output of the wrong
/// shape. It is raised where a provider's output is read, so a load and <c>doclens models</c> can forgive exactly it,
/// unlike <c>InvalidOperationException</c>, which doclens's own defects also raise.
/// </summary>
internal sealed class ProviderException : Exception
{
    public ProviderException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}
