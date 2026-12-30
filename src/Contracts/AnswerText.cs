namespace DocLensMcp.Contracts;

/// <summary>
/// Marks a field that quotes a label from text doclens did not write (a status, a title, a front matter
/// field, a value a caller sent); an answer carries at most <see cref="QuotedText.Max"/> characters of it.
/// A string field marked neither this, <see cref="WholeTextAttribute"/> nor
/// <see cref="IdentifierAttribute"/> is prose, cut at <see cref="QuotedText.Prose"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class QuotedAttribute : Attribute
{
}

/// <summary>
/// Marks a field that carries a document's text already bounded where it was made, by the size the caller
/// asked for (<c>get</c>'s <c>maxChars</c>) or by the size an answer is held to (<c>search</c>'s passages),
/// so the wire cuts nothing more of it.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class WholeTextAttribute : Attribute
{
}

/// <summary>
/// Marks a field that carries an identifier a caller passes back (a source, a heading path, a key
/// <c>get</c> takes). The wire never cuts it, because a cut identifier names nothing; it is refused
/// where it enters when longer than <see cref="Identifiers.MaxLength"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class IdentifierAttribute : Attribute
{
}

/// <summary>
/// Marks a field an answer omits when it is null, for a field that most answers do not carry. Every
/// other null is written, so an agent can read <c>failure: null</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class OmittedWhenNullAttribute : Attribute
{
}

/// <summary>
/// Marks a field whose value's own fields an answer writes in its place, so what several answers share is one type and
/// no answer nests it.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class InlinedAttribute : Attribute
{
}
