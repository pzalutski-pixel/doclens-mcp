using DocLensMcp.Storage;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Matches one document's pieces against the units already stored for it. A piece at a unit's key
/// (heading path and position under it) is that unit, its text changed or not; any other is a new unit, and a unit no
/// piece's key matches is deleted. A renamed heading is therefore pieces removed and added, exactly as in
/// an index built from the document as it is now. A unit whose text, table header or what it is searched by changed is
/// written again whole; one with none of them changed is rewritten only when its place moved (its order, offsets or lines)
/// or the text it is embedded from did, as a new title moves it.
/// </summary>
internal sealed class UnitReconciler
{
    private readonly ICorpusContext _context;

    public UnitReconciler(ICorpusContext context)
    {
        _context = context;
    }

    /// <summary>How many pieces are reconciled between checks of the call's token.</summary>
    private const int PiecesPerCheck = 256;

    /// <summary>
    /// Reconciles one source's pieces, under its document's <paramref name="title"/>, which the text each
    /// is embedded from begins with. The token is checked every few hundred pieces inside the source's
    /// transaction, so a call that runs out of time here writes none of them.
    /// </summary>
    public void Reconcile(string sourceId, string title, IReadOnlyList<Piece> pieces, SyncCounters c,
        CancellationToken cancellationToken)
    {
        var units = _context.Units;
        var stored = units.InSource(sourceId);
        var byKey = new Dictionary<(string, int), UnitRow>();
        foreach (var u in stored)
            byKey.TryAdd((u.HeadingPath, u.Position), u);
        var unmatched = stored.Select(u => u.Id).ToHashSet();

        for (var i = 0; i < pieces.Count; i++)
        {
            if (i % PiecesPerCheck == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var piece = pieces[i];
            var bodyHash = ContentHash.Of(piece.Text);
            var embedKey = EmbeddedText.Key(title, piece.HeadingPath, piece.Place.TableHeader, piece.Text, piece.Place.Searched);

            if (!byKey.TryGetValue((piece.HeadingPath, piece.Place.Position), out var same) || !unmatched.Remove(same.Id))
            {
                units.Insert(sourceId, piece.HeadingPath, bodyHash, piece.Text, piece.Place, embedKey);
                c.Added++;
            }
            else if (same.BodyHash != bodyHash || same.TableHeader != piece.Place.TableHeader || same.Searched != piece.Place.Searched)
            {
                units.ChangeBody(same.Id, bodyHash, piece.Text, piece.Place, embedKey);
                c.Changed++;
            }
            else
            {
                c.Skipped++;
                if (same.Place != piece.Place || same.EmbedKey != embedKey)
                    units.UpdatePosition(same.Id, piece.Place, embedKey);
            }
        }

        foreach (var id in unmatched)
        {
            units.Delete(id);
            c.Removed++;
        }
    }

    /// <summary>Deletes every unit of a source that is gone.</summary>
    public void RemoveAll(string sourceId, SyncCounters c) => c.Removed += _context.Units.DeleteInSource(sourceId);
}
