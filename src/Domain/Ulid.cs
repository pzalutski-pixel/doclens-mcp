using System.Security.Cryptography;

namespace DocLensMcp.Domain;

/// <summary>
/// ULID-style ids: a prefix (unt_ for a piece, emb_ for the embedding worker that holds leases) and 26
/// Crockford base32 characters. <see cref="New(string, DateTimeOffset)"/> mints them in time order.
/// </summary>
internal static class Ulid
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>
    /// A new id for <paramref name="at"/>: a 48-bit millisecond timestamp and 80 random bits. Within one
    /// millisecond the random part increments, so ids sort in mint order.
    /// </summary>
    public static string New(string prefix, DateTimeOffset at)
    {
        Span<byte> bytes = stackalloc byte[16];
        var ms = (ulong)at.ToUnixTimeMilliseconds();
        lock (_monotonic)
        {
            if (ms == _lastMs)
            {
                for (var i = 9; i >= 0 && ++_lastRandom[i] == 0; i--)
                {
                }
            }
            else
            {
                RandomNumberGenerator.Fill(_lastRandom);
                _lastMs = ms;
            }
            _lastRandom.CopyTo(bytes[6..]);
        }
        for (var i = 5; i >= 0; i--)
        {
            bytes[i] = (byte)(ms & 0xFF);
            ms >>= 8;
        }
        return prefix + "_" + Encode(bytes);
    }

    private static readonly object _monotonic = new();
    private static readonly byte[] _lastRandom = new byte[10];
    private static ulong _lastMs = ulong.MaxValue;

    // 128 bits → 26 base32 chars (the first char carries only 3 bits).
    private static string Encode(ReadOnlySpan<byte> bytes)
    {
        Span<char> chars = stackalloc char[26];
        ulong hi = 0, lo = 0;
        for (var i = 0; i < 8; i++)
            hi = (hi << 8) | bytes[i];
        for (var i = 8; i < 16; i++)
            lo = (lo << 8) | bytes[i];
        // Treat as a 128-bit number; peel 5 bits at a time from the low end.
        for (var i = 25; i >= 0; i--)
        {
            chars[i] = Alphabet[(int)(lo & 0x1F)];
            lo = (lo >> 5) | ((hi & 0x1F) << 59);
            hi >>= 5;
        }
        return new string(chars);
    }
}
