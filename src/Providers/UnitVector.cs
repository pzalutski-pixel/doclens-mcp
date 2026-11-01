namespace DocLensMcp.Providers;

/// <summary>How every embedder hands back a vector: as the unit vector in its direction, or not at all.</summary>
internal static class UnitVector
{
    /// <summary>
    /// The unit vector in the same direction, or null for a zero-norm vector or one with a NaN or infinite
    /// component, which would otherwise be stored as unit length and mislead every later cosine. The norm is
    /// taken in double, so finite components whose squares overflow a float still give their direction.
    /// </summary>
    public static float[]? Of(float[] v)
    {
        var squares = 0.0;
        foreach (var x in v)
        {
            if (!float.IsFinite(x))
                return null;
            squares += (double)x * x;
        }
        if (squares == 0)
            return null;
        var norm = Math.Sqrt(squares);
        return v.Select(x => (float)(x / norm)).ToArray();
    }
}
