using System.Reflection;

namespace DocLensMcp.Configuration;

/// <summary>
/// Identifies the running build by its version and the compiled module's id, so a rebuild from changed
/// source is a new build and one build run twice is the same. Each build keeps an index of its own, so a
/// document one build could not parse is read again by another.
/// </summary>
internal static class BuildIdentity
{
    public static string Current { get; } = Of(typeof(BuildIdentity).Assembly);

    private static string Of(Assembly assembly) =>
        (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
        + "/" + assembly.ManifestModule.ModuleVersionId.ToString("N");
}
