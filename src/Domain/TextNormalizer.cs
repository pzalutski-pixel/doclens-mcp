using System.Text;

namespace DocLensMcp.Domain;

/// <summary>
/// Canonical text for hashing and storage: BOM stripped, Unicode
/// NFC, line endings to LF, trailing whitespace stripped per line, runs of
/// blank lines collapsed to one, leading/trailing blank lines trimmed. A file
/// saved with CRLF on Windows normalizes to the same bytes as its LF twin.
/// </summary>
internal static class TextNormalizer
{
    public static string Normalize(string raw) => Normalize(raw, null);

    /// <summary>
    /// The canonical text, and in <paramref name="origins"/>, when given, one entry per line of it: the
    /// index, counted from 0, of the line of <paramref name="raw"/> it was read from, where CR LF, CR and
    /// LF each end a line. A blank line stands for the run of blank lines it collapses and is given the
    /// first of them; an empty result is one line, given 0.
    /// </summary>
    public static string Normalize(string raw, List<int>? origins)
    {
        if (raw.Length == 0)
        {
            origins?.Add(0);
            return raw;
        }
        var text = raw.TrimStart((char)0xFEFF);
        if (!text.IsNormalized(NormalizationForm.FormC))
            text = text.Normalize(NormalizationForm.FormC);
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');

        var sb = new StringBuilder(text.Length);
        var pendingBlank = false;
        var blankAt = 0;
        var wroteAny = false;
        var index = -1;
        foreach (var rawLine in text.Split('\n'))
        {
            index++;
            var line = rawLine.TrimEnd(' ', '\t', '\f', '\v');
            if (line.Length == 0)
            {
                if (wroteAny && !pendingBlank)
                    (pendingBlank, blankAt) = (true, index);
                continue;
            }
            if (pendingBlank)
            {
                sb.Append('\n');
                origins?.Add(blankAt);
                pendingBlank = false;
            }
            if (wroteAny)
                sb.Append('\n');
            sb.Append(line);
            origins?.Add(index);
            wroteAny = true;
        }
        if (!wroteAny)
            origins?.Add(0);
        return sb.ToString();
    }
}
