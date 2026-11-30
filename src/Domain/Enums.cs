namespace DocLensMcp.Domain;

/// <summary>
/// The answer contract's verdict. Its wire spellings, <c>complete</c> and <c>best_effort</c>, come only
/// from <see cref="Enums.Wire(Completeness)"/>, because Domain holds no JSON and renaming a member must not change the wire.
/// </summary>
internal enum Completeness
{
    Complete,
    BestEffort
}

/// <summary>
/// ok: the piece is in its document. removed: the piece is gone from its document; a piece that comes back
/// under the same heading path revives it.
/// </summary>
internal enum UnitState { Ok, Removed }

/// <summary>
/// Which rule found a call doing a load's work, and so bounded as a load is; its TIMEOUT hint names it.
/// A sync that reads or removes more than half the listing, or more than a call's share of documents.
/// </summary>
internal enum LoadsWork { MostOfTheListing, MoreThanACallsShare }

/// <summary>The lowercase spellings of <see cref="Completeness"/> on the wire and of <see cref="UnitState"/> in the store; parsing is strict.</summary>
internal static class Enums
{
    public static string Wire(Completeness c) => c == Completeness.Complete ? "complete" : "best_effort";

    public static Completeness ParseCompleteness(string s) => s switch
    {
        "complete" => Completeness.Complete,
        "best_effort" => Completeness.BestEffort,
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "unknown completeness")
    };

    public static UnitState ParseUnitState(string s) => s switch
    {
        "ok" => UnitState.Ok,
        "removed" => UnitState.Removed,
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "unknown unit state")
    };
}
