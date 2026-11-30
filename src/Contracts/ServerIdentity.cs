namespace DocLensMcp.Contracts;

/// <summary>Who answers: the name and version doclens reports on the wire and in health_check.</summary>
internal static class ServerIdentity
{
    public const string Name = "doclens";

    /// <summary>The three-part assembly version, or null when the assembly carries none.</summary>
    public static string? Version => typeof(ServerIdentity).Assembly.GetName().Version?.ToString(3);
}
