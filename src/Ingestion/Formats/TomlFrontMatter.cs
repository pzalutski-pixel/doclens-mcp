using Tomlyn;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace DocLensMcp.Ingestion;

/// <summary>
/// A TOML front matter block's top-level keys, read by Tomlyn's syntax parser. The block is front
/// matter when it parses without an error and holds a key and a value, at its top level or under a
/// table; what a table holds is not the page's own, so only the keys before the first table header are
/// its entries. The parser recurses into arrays and inline tables, so it is held to
/// <see cref="FrontMatter.MaxDepth"/> levels by its own bound, which throws before the stack is deep. A
/// key is named as TOML reads it: bare or quoted parts joined by dots, a part no bare key can spell in
/// double quotes; a one-part key is that part's text unless it holds a dot, when it is quoted too, so
/// the key <c>"a.b"</c> is never the dotted key <c>a.b</c>. A value is a scalar (a string as TOML
/// decodes it, any other as written) or the scalars of an array of them; any other is none.
/// </summary>
internal static class TomlFrontMatter
{
    private static readonly TomlSerializerOptions _options = new() { MaxDepth = FrontMatter.MaxDepth };

    public static FrontMatterEntries Read(string block)
    {
        DocumentSyntax document;
        try
        {
            document = SyntaxParser.Parse(block, _options, sourceName: null, validate: false);
        }
        catch (TomlException)
        {
            // The parser reports what it cannot read as diagnostics; what it throws as its own is its depth bound.
            return FrontMatterEntries.Deep;
        }
        catch (ArgumentException thrown)
        {
            // The parser fails so on some text it should report as a syntax error, an escape the block ends inside among them.
            return FrontMatterEntries.Failed(thrown);
        }
        // Text that is no TOML is no front matter, and where the parser refused it is kept: its lines count from 0.
        if (document.HasErrors)
            return FrontMatterEntries.Refused(document.Diagnostics.First(d => d.Kind == DiagnosticMessageKind.Error).Span.Start.Line + 1);
        var entries = new List<FrontMatterEntry>();
        foreach (var pair in document.KeyValues)
        {
            if (pair.Key is not { } key)
                return FrontMatterEntries.None;
            var end = (pair.Value?.Span ?? key.Span).End.Offset + 1;
            entries.Add(new FrontMatterEntry(Name(key), ValueOf(pair.Value), pair.Span.Start.Line + 1, key.Span.Start.Offset, end));
        }
        var keyed = entries.Count > 0 || document.Tables.Any(table => table.Items.ChildrenCount > 0);
        return keyed ? new FrontMatterEntries(entries, IsMapping: true, Unread: null) : FrontMatterEntries.None;
    }

    private static string Name(KeySyntax key)
    {
        var parts = new List<string> { Part(key.Key) };
        foreach (var dotted in key.DotKeys)
            parts.Add(Part(dotted.Key));
        return parts.Count == 1 && !parts[0].Contains('.', StringComparison.Ordinal)
            ? parts[0]
            : string.Join('.', parts.Select(Spelled));
    }

    private static string Part(BareKeyOrStringValueSyntax? part) => part switch
    {
        BareKeySyntax bare => bare.Key?.Text ?? "",
        StringValueSyntax quoted => quoted.Value ?? "",
        _ => ""
    };

    /// <summary>A part as a dotted key writes it: bare when a bare key can spell it, else a basic string with its escapes.</summary>
    private static string Spelled(string part) =>
        part.Length > 0 && part.All(c => char.IsLetterOrDigit(c) || c is '_' or '-')
            ? part
            : "\"" + part.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string? ValueOf(ValueSyntax? value)
    {
        if (value is not ArraySyntax array)
            return ScalarOf(value);
        var items = array.Items.Select(item => ScalarOf(item.Value)).ToList();
        return items.Contains(null) ? null : FrontMatterEntry.ListOf(items.OfType<string>().ToList());
    }

    private static string? ScalarOf(ValueSyntax? value) => value switch
    {
        StringValueSyntax text => text.Value,
        IntegerValueSyntax number => number.Token?.Text,
        FloatValueSyntax number => number.Token?.Text,
        BooleanValueSyntax flag => flag.Token?.Text,
        DateTimeValueSyntax time => time.Token?.Text,
        _ => null
    };
}
