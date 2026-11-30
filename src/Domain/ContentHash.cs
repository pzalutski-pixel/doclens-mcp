using System.Security.Cryptography;
using System.Text;

namespace DocLensMcp.Domain;

/// <summary>Lowercase hex SHA-256 of normalized text as UTF-8, or of raw bytes; the same input hashes the same on every OS.</summary>
internal static class ContentHash
{
    public static string Of(string normalizedText) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedText)));

    /// <summary>
    /// The hash of a source's bytes as its connector returned them, which decides whether the source
    /// changed. Different bytes can decode to the same text (an encoded U+FFFD and an invalid UTF-8
    /// byte), so the bytes are hashed rather than the text.
    /// </summary>
    public static string Of(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
