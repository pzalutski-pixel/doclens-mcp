using System.Numerics.Tensors;

namespace DocLensMcp.Storage;

/// <summary>
/// Exact similarity over the vectors of the pieces, held in memory: one contiguous float32 array of unit vectors, a
/// SIMD dot product with each, and no approximate index. It is kept in step with the pieces as they are added, changed
/// and removed.
/// </summary>
internal sealed class VectorIndex
{
    private readonly int _dimensions;
    private readonly List<string> _ids = new();
    private readonly Dictionary<string, int> _slot = new(StringComparer.Ordinal);
    private float[] _data = Array.Empty<float>();

    public VectorIndex(int dimensions)
    {
        _dimensions = dimensions;
    }

    public int Dimensions => _dimensions;

    public int Count => _ids.Count;

    public bool Contains(string id) => _slot.ContainsKey(id);

    /// <summary>Holds <paramref name="vector"/> as the vector of <paramref name="id"/>, in place of any it had.</summary>
    public void Upsert(string id, ReadOnlySpan<float> vector)
    {
        if (vector.Length != _dimensions)
            throw new ArgumentException($"a vector of {vector.Length} dimensions given to an index of {_dimensions}", nameof(vector));
        if (!_slot.TryGetValue(id, out var slot))
        {
            slot = _ids.Count;
            _slot[id] = slot;
            _ids.Add(id);
            if (_data.Length < _ids.Count * _dimensions)
                Array.Resize(ref _data, Math.Max(_ids.Count * _dimensions, Math.Max(_data.Length * 2, 64 * _dimensions)));
        }
        vector.CopyTo(_data.AsSpan(slot * _dimensions, _dimensions));
    }

    /// <summary>Removes the vector of <paramref name="id"/>, moving the last slot into its place.</summary>
    public void Remove(string id)
    {
        if (!_slot.Remove(id, out var slot))
            return;
        var last = _ids.Count - 1;
        if (slot != last)
        {
            _data.AsSpan(last * _dimensions, _dimensions).CopyTo(_data.AsSpan(slot * _dimensions, _dimensions));
            var moved = _ids[last];
            _ids[slot] = moved;
            _slot[moved] = slot;
        }
        _ids.RemoveAt(last);
    }

    /// <summary>
    /// The <paramref name="k"/> ids whose vectors are nearest <paramref name="query"/> by cosine, nearest first, ties by id: of
    /// those <paramref name="among"/> holds, or of all when it is null.
    /// </summary>
    public List<(string Id, float Score)> Search(ReadOnlySpan<float> query, int k, IReadOnlySet<string>? among)
    {
        if (query.Length != _dimensions)
            throw new ArgumentException($"a query of {query.Length} dimensions given to an index of {_dimensions}", nameof(query));
        var scored = new List<(string Id, float Score)>(_ids.Count);
        for (var i = 0; i < _ids.Count; i++)
        {
            if (among?.Contains(_ids[i]) != false)
                scored.Add((_ids[i], TensorPrimitives.Dot(_data.AsSpan(i * _dimensions, _dimensions), query)));
        }
        return scored.OrderByDescending(s => s.Score).ThenBy(s => s.Id, StringComparer.Ordinal).Take(k).ToList();
    }
}
