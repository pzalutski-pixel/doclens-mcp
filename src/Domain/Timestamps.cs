using System.Globalization;

namespace DocLensMcp.Domain;

/// <summary>The one timestamp format doclens stores and reports: UTC ISO 8601 with milliseconds and a literal Z.</summary>
internal static class Timestamps
{
    public static string Format(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>The day, in UTC, of a time <see cref="Format"/> wrote, such as <c>2026-10-31</c>; null for an empty one.</summary>
    public static string? Day(string timestamp) => timestamp.Length == 0 ? null : timestamp[..10];
}
