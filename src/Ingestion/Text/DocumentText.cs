using System.Text;

namespace DocLensMcp.Ingestion.Text;

/// <summary>A document's bytes as text, and what could not be read of them, when anything could not.</summary>
internal sealed record DecodedText(string Text, string? Problem);

/// <summary>
/// How a document's bytes become text. A byte-order mark names the encoding; otherwise the encoding
/// the document declares (an HTML page's meta charset); otherwise UTF-16 when the bytes have its NUL pattern in each half of the
/// sample and read as text in it, as ASCII text written as UTF-16 without a mark does
/// (<see cref="Utf16WithoutMark"/>); otherwise UTF-8. A byte sequence the encoding cannot read becomes
/// U+FFFD and is counted as the document's problem: a document is never refused, and never quietly
/// altered. A NUL left in the text, a declared encoding this build does not know (read as UTF-8), and
/// a declared single-byte encoding for bytes that are UTF-8 are stated too. A declared label is read as
/// the web reads labels (<see cref="EncodingLabels"/>). Every code page .NET can read is registered, so
/// windows-1252 and ISO-8859-x decode.
/// </summary>
internal static class DocumentText
{
    static DocumentText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static DecodedText Decode(ReadOnlySpan<byte> bytes, string? declared)
    {
        var (encoding, preamble) = FromByteOrderMark(bytes);
        string? unknown = null;
        if (encoding == null && !string.IsNullOrWhiteSpace(declared))
        {
            encoding = EncodingLabels.Resolve(declared);
            if (encoding == null)
                unknown = declared.Trim();
        }
        var byDeclaration = encoding != null && preamble == 0;
        string? thin = null;
        if (encoding == null && unknown == null && string.IsNullOrWhiteSpace(declared))
            (encoding, thin) = Utf16WithoutMark.Tell(bytes);
        encoding ??= new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var body = bytes[preamble..];

        var counting = new CountingFallback();
        var strict = (Encoding)encoding.Clone();
        strict.DecoderFallback = counting;
        strict.GetCharCount(body);
        var replaced = counting.Count;
        var text = replaced == 0 ? encoding.GetString(body) : ReplacingCopy(encoding).GetString(body);

        var problems = new List<string>();
        if (thin != null)
            problems.Add(thin);
        if (unknown != null)
            problems.Add($"declared encoding '{QuotedText.Of(unknown)}' is not one this build reads; read as UTF-8");
        if (replaced > 0)
        {
            problems.Add($"{replaced} byte sequence{(replaced == 1 ? " is" : "s are")} not valid {encoding.WebName} "
                + "and read as U+FFFD");
        }
        if (byDeclaration && encoding.IsSingleByte && ContradictedByUtf8(body))
        {
            problems.Add($"the bytes are UTF-8 with characters beyond ASCII, and the declared encoding is {encoding.WebName}; "
                + $"read as {encoding.WebName}");
        }
        var nuls = text.AsSpan().Count((char)0);
        if (nuls > 0)
        {
            problems.Add($"{nuls} NUL character{(nuls == 1 ? " is" : "s are")} in the text read as {encoding.WebName}; "
                + "it may be in another encoding");
        }
        return new DecodedText(text, problems.Count == 0 ? null : string.Join("; ", problems));
    }

    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Whether bytes a single-byte encoding was declared for are UTF-8 instead: more than one sequence
    /// beyond ASCII, and every byte beyond ASCII part of a valid UTF-8 sequence. Text in a single-byte
    /// encoding almost never is (a letter beyond ASCII followed by an ASCII one is no UTF-8), so such
    /// bytes say the declaration is wrong. One sequence says nothing: an accented capital before
    /// punctuation in windows-1252, "É…", is the bytes C9 85, which UTF-8 reads as one character.
    /// </summary>
    private static bool ContradictedByUtf8(ReadOnlySpan<byte> bytes)
    {
        // In bytes that are valid UTF-8, every sequence beyond ASCII begins with the one byte of it at 0xC0 or above.
        var sequences = 0;
        foreach (var b in bytes)
        {
            if (b >= 0xC0)
                sequences++;
        }
        if (sequences < 2)
            return false;
        try
        {
            _strictUtf8.GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>The encoding a byte-order mark names, and how many bytes the mark is; (null, 0) without one.</summary>
    private static (Encoding? Encoding, int Preamble) FromByteOrderMark(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            return (new UTF8Encoding(false), 3);
        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }))
            return (new UTF32Encoding(bigEndian: false, byteOrderMark: false), 4);
        if (bytes.StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF }))
            return (new UTF32Encoding(bigEndian: true, byteOrderMark: false), 4);
        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE }))
            return (new UnicodeEncoding(bigEndian: false, byteOrderMark: false), 2);
        if (bytes.StartsWith(new byte[] { 0xFE, 0xFF }))
            return (new UnicodeEncoding(bigEndian: true, byteOrderMark: false), 2);
        return (null, 0);
    }

    private static Encoding ReplacingCopy(Encoding encoding)
    {
        var copy = (Encoding)encoding.Clone();
        copy.DecoderFallback = new DecoderReplacementFallback("�");
        return copy;
    }

    /// <summary>A fallback that reads every sequence it is handed as one U+FFFD and counts them.</summary>
    private sealed class CountingFallback : DecoderFallback
    {
        public int Count { get; private set; }

        public override int MaxCharCount => 1;

        public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer(this);

        private sealed class Buffer : DecoderFallbackBuffer
        {
            private readonly CountingFallback _owner;
            private bool _pending;

            public Buffer(CountingFallback owner)
            {
                _owner = owner;
            }

            public override int Remaining => _pending ? 1 : 0;

            public override bool Fallback(byte[] bytesUnknown, int index)
            {
                _owner.Count++;
                _pending = true;
                return true;
            }

            public override char GetNextChar()
            {
                if (!_pending)
                    return '\0';
                _pending = false;
                return '�';
            }

            public override bool MovePrevious() => false;
        }
    }
}
