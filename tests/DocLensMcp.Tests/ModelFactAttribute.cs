namespace DocLensMcp.Tests;

/// <summary>
/// A test that runs the default embedding model itself. It runs when DOCLENS_TEST_MODEL_DIR names a folder, whose model
/// file it then needs, so a folder without the file fails it; without the variable it is skipped, saying how to run it. The
/// variable is not one doclens reads, so setting it leaves every other test on its stand-in models.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ModelFactAttribute : FactAttribute
{
    /// <summary>The variable that names the folder.</summary>
    public const string Variable = "DOCLENS_TEST_MODEL_DIR";

    /// <summary>The folder holding the model file, or null when none is named.</summary>
    public static string? ModelDir { get; } =
        Environment.GetEnvironmentVariable(Variable) is { } folder && !string.IsNullOrWhiteSpace(folder) ? Path.GetFullPath(folder) : null;

    public ModelFactAttribute()
    {
        if (ModelDir == null)
            Skip = $"needs the default embedding model: run `doclens models`, then set {Variable} to the folder it names";
    }
}
