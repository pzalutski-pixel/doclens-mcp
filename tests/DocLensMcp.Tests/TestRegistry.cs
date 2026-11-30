namespace DocLensMcp.Tests;

/// <summary>
/// The published tool surface without a server: one throwaway tool set, read
/// for its definitions and schemas. Nothing here touches a corpus.
/// </summary>
internal static class TestRegistry
{
    private static readonly ToolRegistry _registry = Build();

    public static IReadOnlyList<ToolDefinition> Definitions => _registry.Definitions;

    public static List<object> BuildToolSchemas() => _registry.BuildToolSchemas();

    private static ToolRegistry Build()
    {
        using var tools = Composition.ForTests(new DocLensConfig()).Tools;
        return new ToolRegistry(tools.Operations);
    }
}
