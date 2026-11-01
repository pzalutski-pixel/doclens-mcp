using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using DocLensMcp.Contracts;

namespace DocLensMcp.Protocol;

/// <summary>
/// Bounds every string a contract or domain record holds as the wire writes it, alone, in a list or
/// as a map value: <see cref="QuotedText.Max"/> for a <see cref="QuotedAttribute"/> label, nothing
/// for <see cref="WholeTextAttribute"/> or <see cref="IdentifierAttribute"/> fields, which are
/// bounded where they enter, and <see cref="QuotedText.Prose"/> for the rest. Map keys are written
/// whole, since keys cut to one length could collide. Only the written output changes: the records
/// are untouched and the JSON-RPC envelope around an answer is never cut. Nothing is redacted here;
/// strings made from the configuration or a corpus path are redacted where made.
/// </summary>
internal static class AnswerStrings
{
    public static void Bound(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object || !IsAnswer(type.Type))
            return;
        foreach (var property in type.Properties)
        {
            // A field written only when it has a value.
            if (property.AttributeProvider?.IsDefined(typeof(OmittedWhenNullAttribute), inherit: false) == true)
                property.ShouldSerialize = (_, value) => value != null;
            if (property.Get is not { } get || Limit(property.AttributeProvider) is not { } max)
                continue;
            if (property.PropertyType == typeof(string))
                property.Get = owner => get(owner) is string s ? QuotedText.Of(s, max) : null;
            else if (property.PropertyType == typeof(string[]))
                property.Get = owner => (get(owner) as string[])?.Select(s => QuotedText.Of(s, max)).ToArray();
            else if (property.PropertyType == typeof(IReadOnlyList<string>))
                property.Get = owner => (get(owner) as IReadOnlyList<string>)?.Select(s => QuotedText.Of(s, max)).ToList();
            else if (property.PropertyType == typeof(IReadOnlyDictionary<string, string>))
                property.Get = owner => (get(owner) as IReadOnlyDictionary<string, string>)?.ToDictionary(
                    p => p.Key, p => QuotedText.Of(p.Value, max), StringComparer.Ordinal);
        }
    }

    /// <summary>The records a tool answers with: every contract, and the domain records an answer carries whole (a sync report).</summary>
    private static bool IsAnswer(Type type) =>
        type.Namespace is "DocLensMcp.Contracts" or "DocLensMcp.Domain";

    private static int? Limit(ICustomAttributeProvider? member)
    {
        if (member == null)
            return QuotedText.Prose;
        if (member.IsDefined(typeof(WholeTextAttribute), inherit: false) || member.IsDefined(typeof(IdentifierAttribute), inherit: false))
            return null;
        return member.IsDefined(typeof(QuotedAttribute), inherit: false) ? QuotedText.Max : QuotedText.Prose;
    }
}
