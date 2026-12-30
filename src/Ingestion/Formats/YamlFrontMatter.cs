using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace DocLensMcp.Ingestion;

/// <summary>
/// A YAML front matter block's top-level keys, read by YamlDotNet's event parser and nothing else of
/// it: no deserializer runs, no type is made from the text, and an alias is one event, never expanded.
/// The block is front matter when it is one document whose root is a mapping; a key's value is the
/// scalar it holds as YAML reads one (quoted, folded or multi-line), or the scalars of a list of them. Any
/// other structure is passed over, its depth counted so a block nested deeper than
/// <see cref="FrontMatter.MaxDepth"/> is not read. The parser is a state machine, so no nesting reaches the stack.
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
                if (!Passed(parser, key, out _))
                    return FrontMatterEntries.Deep;
                if (Next(parser) is not { } first)
                    return FrontMatterEntries.None;
                if (!Passed(parser, first, out var value))
                    return FrontMatterEntries.Deep;
                if (key is Scalar name)
                    entries.Add(new FrontMatterEntry(name.Value, value, (int)key.Start.Line, (int)key.Start.Index, (int)parser.Current!.End.Index));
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
    /// Reads what an event opens to its end, and gives in <paramref name="value"/> the scalar it is or, when it is a list
    /// that holds nothing else, the scalars in it. A scalar or an alias is one event and is already read; of a collection
    /// the depth is counted, and it is false when that goes past <see cref="FrontMatter.MaxDepth"/>.
    /// </summary>
    private static bool Passed(IParser parser, ParsingEvent first, out string? value)
    {
        value = ScalarOf(first);
        if (first is not (MappingStart or SequenceStart))
            return true;
        var items = first is SequenceStart ? new List<string>() : null;
        // The block's own mapping is the first level, so a collection under one of its keys is the second.
        var depth = 2;
        while (depth > 1 && Next(parser) is { } next)
        {
            if (next is (MappingStart or SequenceStart) && ++depth > FrontMatter.MaxDepth)
                return false;
            if (next is (MappingEnd or SequenceEnd))
                depth--;
            if (next is MappingStart or SequenceStart or AnchorAlias)
                items = null;
            else if (ScalarOf(next) is { } item)
                items?.Add(item);
        }
        value = items == null ? null : FrontMatterEntry.ListOf(items);
        return true;
    }
}
