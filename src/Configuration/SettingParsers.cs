namespace DocLensMcp.Configuration;

/// <summary>
/// How each DOCLENS_* value is read: pure functions from a setting's text to the value doclens uses, each
/// adding to the given list which value it could not use and what it used instead. They are separate from
/// <see cref="DocLensConfig"/> so each guard is unit-testable.
/// </summary>
internal static class SettingParsers
{
    /// <summary>
    /// A comma-separated glob list. An empty entry (a trailing or doubled comma) draws a warning, and a list
    /// with no pattern falls back to the unset default. With <paramref name="noneMeansNone"/>, the word
    /// <c>none</c> means an empty list, since a blank variable reads as unset and some MCP clients drop empty values.
    /// </summary>
    internal static IReadOnlyList<string> ParseGlobs(string? configured, string name,
        IReadOnlyList<string> fallback, List<string> warnings, bool noneMeansNone = false)
    {
        if (configured == null)
            return fallback;
        if (noneMeansNone && configured.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<string>();
        var globs = new List<string>();
        var empty = false;
        foreach (var part in configured.Split(','))
        {
            var glob = part.Trim();
            if (glob.Length == 0)
                empty = true;
            else
                globs.Add(glob);
        }
        if (empty && configured.Trim().Length > 0)
            warnings.Add($"{name}='{configured}' has an empty entry; it was ignored");
        if (globs.Count > 0)
            return globs;
        warnings.Add($"{name}='{configured}' names no pattern; using {string.Join(", ", fallback)}");
        return fallback;
    }

    /// <summary>
    /// A positive int. An unset setting is the fallback; one that is not a number, or is zero or negative, is the
    /// fallback with a warning saying which setting it could not read and what it used instead.
    /// </summary>
    internal static int ParsePositiveInt(string? configured, int fallback, string name, List<string> warnings)
    {
        if (configured == null)
            return fallback;
        if (!int.TryParse(configured, out var parsed))
        {
            warnings.Add($"{name}='{configured}' is not a number; using {fallback}");
            return fallback;
        }
        if (parsed <= 0)
        {
            warnings.Add($"{name}='{configured}' is not a positive number; using {fallback}");
            return fallback;
        }
        return parsed;
    }

    /// <summary>The same rule over a count that can outgrow an int: a file size in bytes.</summary>
    internal static long ParsePositiveLong(string? configured, long fallback, string name, List<string> warnings)
    {
        if (configured == null)
            return fallback;
        if (!long.TryParse(configured, out var parsed))
        {
            warnings.Add($"{name}='{configured}' is not a number; using {fallback}");
            return fallback;
        }
        if (parsed <= 0)
        {
            warnings.Add($"{name}='{configured}' is not a positive number; using {fallback}");
            return fallback;
        }
        return parsed;
    }

    /// <summary>The most seconds a timeout setting runs at: a day, well inside the longest time a timer takes.</summary>
    public const int MaxSeconds = 86_400;

    /// <summary>
    /// A number of seconds a timer is set from: positive, as every count is,
    /// and at most <see cref="MaxSeconds"/>. A value past a day is a warning
    /// and runs at a day, so no value a user can set reaches a timer that throws.
    /// </summary>
    internal static int ParseSeconds(string? configured, int fallback, string name, List<string> warnings)
    {
        if (configured != null && long.TryParse(configured, out var parsed) && parsed > MaxSeconds)
        {
            warnings.Add($"{name}='{configured}' is more than {MaxSeconds} seconds; using {MaxSeconds}");
            return MaxSeconds;
        }
        return ParsePositiveInt(configured, fallback, name, warnings);
    }

    /// <summary>
    /// A boolean, true for <c>true</c> in any case or <c>1</c>, warning about a word it does not know: "yes"
    /// and "on" are both false here, and a setting somebody believes is in force must not be silently off.
    /// </summary>
    internal static bool ParseBool(string? configured, string name, List<string> warnings)
    {
        var value = ParseBool(configured);
        if (configured != null && !_booleanWords.Contains(configured.Trim()))
            warnings.Add($"{name}='{configured}' is not one of true, false, 1, 0; using {(value ? "true" : "false")}");
        return value;
    }

    private static readonly HashSet<string> _booleanWords =
        new(new[] { "true", "false", "1", "0" }, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A switch: <c>on</c> or <c>off</c>, matched without case. Unset is <paramref name="fallback"/>, and so is any
    /// other word, with a warning saying which setting it could not read and what it used instead.
    /// </summary>
    internal static bool ParseOnOff(string? configured, string name, bool fallback, List<string> warnings)
    {
        if (configured == null)
            return fallback;
        if (string.Equals(configured.Trim(), "on", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(configured.Trim(), "off", StringComparison.OrdinalIgnoreCase))
            return false;
        warnings.Add($"{name}='{configured}' is not one of on, off; using {(fallback ? "on" : "off")}");
        return fallback;
    }

    /// <summary>
    /// The configured severity, matched without case and returned as the name
    /// it matched, so <c>debug</c> is Debug everywhere the level is read; a
    /// word that names no level is Information, and is said to be.
    /// </summary>
    internal static string ParseLogLevel(string? configured, List<string> warnings)
    {
        if (configured == null)
            return "Information";
        var level = Enum.GetNames<LogLevel>().FirstOrDefault(n => n.Equals(configured.Trim(), StringComparison.OrdinalIgnoreCase));
        if (level != null)
            return level;
        warnings.Add($"DOCLENS_LOG_LEVEL='{configured}' is not one of "
            + $"{string.Join(", ", Enum.GetNames<LogLevel>())}; using Information");
        return "Information";
    }

    internal static bool ParseBool(string? configured) =>
        string.Equals(configured?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
        || configured?.Trim() == "1";

    // Unrecognized spellings fall back to strict: the safe default is the
    // verified one, never the one that answers from a possibly stale index.
    internal static SyncMode ParseSyncMode(string? configured) =>
        string.Equals(configured?.Trim(), "manual", StringComparison.OrdinalIgnoreCase)
            ? SyncMode.Manual : SyncMode.Strict;

    internal static SyncMode ParseSyncMode(string? configured, List<string> warnings)
    {
        var mode = ParseSyncMode(configured);
        if (configured != null && mode == SyncMode.Strict
            && !string.Equals(configured.Trim(), "strict", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"DOCLENS_SYNC='{configured}' is not one of strict, manual; using strict");
        }
        return mode;
    }
}
