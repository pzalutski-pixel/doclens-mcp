using System.Globalization;

namespace DocLensMcp.Domain;

/// <summary>The one timestamp format doclens stores and reports: UTC ISO 8601 with milliseconds and a literal Z.</summary>
internal static class Timestamps
{
    public static string Format(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
