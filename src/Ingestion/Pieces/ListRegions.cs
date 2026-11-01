namespace DocLensMcp.Ingestion;

/// <summary>
/// The list items of a normalized text, in document order, an item before the items nested in it, each with the item
/// it is nested in: where a piece is cut as at a paragraph, and what labels a piece of a numbered item.
/// </summary>
internal sealed class ListRegions
{
    private readonly List<ListItem> _items;

    /// <summary>For each item, the index of the item it is nested in, or -1 for an item in no other.</summary>
    private readonly List<int> _parents = new();

    public ListRegions(IReadOnlyList<ListItem> items)
    {
        _items = items.OrderBy(i => i.CharStart).ThenBy(i => i.Depth).ToList();
        var open = new Stack<int>();
        for (var i = 0; i < _items.Count; i++)
        {
            while (open.Count > 0 && (_items[open.Peek()].Depth >= _items[i].Depth || _items[open.Peek()].CharEnd <= _items[i].CharStart))
                open.Pop();
            _parents.Add(open.Count > 0 ? open.Peek() : -1);
            open.Push(i);
        }
    }

    public ListItem this[int index] => _items[index];

    /// <summary>The index of the item <paramref name="index"/> is nested in, or -1 for an item in no other.</summary>
    public int Parent(int index) => _parents[index];

    /// <summary>
    /// The indexes of the items that start from <paramref name="start"/> to before <paramref name="end"/>, are nested at
    /// least <paramref name="depth"/> deep and lie in none of the others, in order.
    /// </summary>
    public IEnumerable<int> Outermost(int start, int end, int depth)
    {
        var after = start;
        for (var i = FirstFrom(start); i < _items.Count && _items[i].CharStart < end; i++)
        {
            if (_items[i].Depth < depth || _items[i].CharStart < after)
                continue;
            yield return i;
            after = _items[i].CharEnd;
        }
    }

    /// <summary>The indexes of the items that start from <paramref name="start"/> to before <paramref name="end"/>, in order.</summary>
    public IEnumerable<int> Starting(int start, int end)
    {
        for (var i = FirstFrom(start); i < _items.Count && _items[i].CharStart < end; i++)
            yield return i;
    }

    /// <summary>The indexes of the items <paramref name="at"/> lies in, innermost first.</summary>
    public IEnumerable<int> Holding(int at)
    {
        // An item that holds the offset holds the last item to start at or before it too, or is that item.
        for (var i = FirstFrom(at + 1) - 1; i >= 0; i = _parents[i])
        {
            if (_items[i].CharEnd > at)
                yield return i;
        }
    }

    /// <summary>The index of the first item that starts at or after <paramref name="at"/>, or the count when none does.</summary>
    private int FirstFrom(int at)
    {
        var (lo, hi) = (0, _items.Count);
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (_items[mid].CharStart < at)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }
}
