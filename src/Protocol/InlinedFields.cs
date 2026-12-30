using System.Text.Json.Serialization.Metadata;
using DocLensMcp.Contracts;

namespace DocLensMcp.Protocol;

/// <summary>Writes the fields of an <see cref="InlinedAttribute"/> field's value in the field's own place.</summary>
internal static class InlinedFields
{
    public static void Write(JsonTypeInfo type)
    {
        for (var place = type.Properties.Count - 1; place >= 0; place--)
        {
            var outer = type.Properties[place];
            if (outer.AttributeProvider?.IsDefined(typeof(InlinedAttribute), inherit: false) != true || outer.Get is not { } value)
                continue;
            type.Properties.RemoveAt(place);
            // The value's own type is read by the same rules, so its fields are bounded and left out as they are anywhere.
            foreach (var (inner, i) in type.Options.GetTypeInfo(outer.PropertyType).Properties.Select((inner, i) => (inner, i)))
            {
                var field = type.CreateJsonPropertyInfo(inner.PropertyType, inner.Name);
                field.Get = owner => inner.Get!(value(owner)!);
                if (inner.ShouldSerialize is { } written)
                    field.ShouldSerialize = (owner, held) => written(value(owner)!, held);
                type.Properties.Insert(place + i, field);
            }
        }
    }
}
