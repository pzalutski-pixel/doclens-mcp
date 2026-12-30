using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace DocLensMcp.Ingestion;

/// <summary>
/// A YAML front matter block's top-level keys, read by YamlDotNet's event parser and nothing else of
/// it: no deserializer runs, no type is made from the text, and an alias is one event, never expanded.
/// The block is front matter when it is one document whose root is a mapping; a key's value is the
/// scalar it holds as YAML reads one (quoted, folded or multi-line), and a structure under a key is
/// passed over, its depth counted so a block nested deeper than <see cref="FrontMatter.MaxDepth"/> is
/// not read. The parser is a state machine, so no nesting reaches the stack.
/// </summary>
internal static class YamlFrontMatter
{
    public static FrontMatterEntries Read(string block)
    {
        try
        {
            var parser = new Parser(new StringReader(block));
            if (Next(parser) is not StreamStart || Next(parser) is not DocumentStart || Next(parser) is not MappingStart)
                return FrontMatterEntries.None;
            var entries = new List<FrontMatterEntry>();
            while (Next(parser) is { } key and not MappingEnd)
            {
                // A key that is a collection names no field; it is passed over like a value.
                if (!PassedOver(parser, key))
                    return FrontMatterEntries.Deep;
                var value = Next(parser);
                if (value == null)
                    return FrontMatterEntries.None;
                if (!PassedOver(parser, value))
                    return FrontMatterEntries.Deep;
                if (key is Scalar name)
                    entries.Add(new FrontMatterEntry(name.Value, ScalarOf(value), (int)key.Start.Line));
            }
            return Next(parser) is DocumentEnd && Next(parser) is StreamEnd && entries.Count > 0
                ? new FrontMatterEntries(entries, IsMapping: true, Unread: null)
                : FrontMatterEntries.None;
        }
        catch (YamlException refused)
        {
            // Text that is no YAML is no front matter: the block is content, as any text is, and where the parser refused it is kept.
            return FrontMatterEntries.Refused((int)refused.Start.Line);
        }
        catch (Exception thrown) when (thrown is InvalidOperationException or ArgumentException)
        {
            // The parser fails so on some text it should report as a syntax error; the block is left unread, and says so.
            return FrontMatterEntries.Failed(thrown);
        }
    }

    private static ParsingEvent? Next(IParser parser) => parser.MoveNext() ? parser.Current : null;

    /// <summary>The scalar a value is, as written, or null for a structure, an alias, or a value YAML reads as none: empty, <c>~</c> or <c>null</c>.</summary>
    private static string? ScalarOf(ParsingEvent value) =>
        value is Scalar scalar && !(scalar.Style == ScalarStyle.Plain && scalar.Value is "" or "~" or "null" or "Null" or "NULL")
            ? scalar.Value
            : null;

    /// <summary>
    /// Reads past the collection an event opens, to its end, counting how deep
    /// it goes; false when it goes past <see cref="FrontMatter.MaxDepth"/>. A
    /// scalar or an alias is one event and is already passed.
    /// </summary>
    private static bool PassedOver(IParser parser, ParsingEvent first)
    {
        if (first is not (MappingStart or SequenceStart))
            return true;
        // The block's own mapping is the first level, so a collection under one of its keys is the second.
        var depth = 2;
        while (depth > 1 && Next(parser) is { } next)
        {
            if (next is (MappingStart or SequenceStart) && ++depth > FrontMatter.MaxDepth)
                return false;
            if (next is (MappingEnd or SequenceEnd))
                depth--;
        }
        return true;
    }
}
