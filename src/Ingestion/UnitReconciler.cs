using DocLensMcp.Storage;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Matches one document's pieces against the units already stored for it. A piece at a live unit's key
/// (heading path and position under it) is that unit, its text changed or not; a piece under a heading
/// path where the document lost a unit revives that unit, one that held the piece's text first; any other
/// is a new unit; a live unit no piece's key matches is removed. A renamed heading is therefore pieces removed and added, exactly as in
/// an index built from the document as it is now. A unit whose text or table header changed is written again whole; one
/// with neither changed is rewritten only when
/// its place moved (its order, offsets or lines) or the text it is embedded from did, as a new title moves it.
/// </summary>
internal sealed class UnitReconciler
{
    private readonly ICorpusContext _context;
    private readonly Func<DateTimeOffset> _clock;

    public UnitReconciler(ICorpusContext context, Func<DateTimeOffset> clock)
    {
        _context = context;
        _clock = clock;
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
        var live = units.LiveInSource(sourceId);
        var lost = new LostUnits(units.RemovedInSource(sourceId));

        var liveByKey = new Dictionary<(string, int), UnitRow>();
        foreach (var u in live)
            liveByKey.TryAdd((u.HeadingPath, u.Position), u);
        var unmatched = new HashSet<string>(live.Select(u => u.Id), StringComparer.Ordinal);

        for (var i = 0; i < pieces.Count; i++)
        {
            if (i % PiecesPerCheck == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var piece = pieces[i];
            var bodyHash = ContentHash.Of(piece.Text);
            var embedKey = EmbeddedText.Key(title, piece.HeadingPath, piece.Place.TableHeader, piece.Text);

            if (liveByKey.TryGetValue((piece.HeadingPath, piece.Place.Position), out var same) && unmatched.Remove(same.Id))
            {
                if (same.BodyHash == bodyHash && same.TableHeader == piece.Place.TableHeader)
                {
                    c.Skipped++;
                    if (same.Place != piece.Place || same.EmbedKey != embedKey)
                        units.UpdatePosition(same.Id, piece.Place, embedKey);
                }
                else
                {
                    units.ChangeBody(same.Id, bodyHash, piece.Text, piece.Place, embedKey);
                    c.Changed++;
                }
                continue;
            }

            // A heading path where the document lost a unit: that unit comes back with the piece's text and place.
            if (lost.Take(piece.HeadingPath, bodyHash) is { } revived)
            {
                units.Revive(revived.Id, piece.HeadingPath, ContentHash.Of(piece.HeadingPath), bodyHash, piece.Text, piece.Place,
                    embedKey);
                c.Revived++;
                continue;
            }

            units.Insert(Ulid.New("unt", _clock()), sourceId, piece.HeadingPath, bodyHash, ContentHash.Of(piece.HeadingPath),
                piece.Text, piece.Place, embedKey);
            c.Added++;
        }

        foreach (var id in unmatched)
        {
            units.MarkRemoved(id);
            c.Removed++;
        }
    }

    /// <summary>Every live unit of a source that is gone.</summary>
    public void RemoveAll(string sourceId, SyncCounters c)
    {
        foreach (var id in _context.Units.LiveIdsInSource(sourceId))
        {
            _context.Units.MarkRemoved(id);
            c.Removed++;
        }
    }

    /// <summary>
    /// The units a document lost, each taken back at most once by the heading path it had: of those at a
    /// path, the one whose text is the piece's first, then the lowest ordinal, then the lowest id. Each
    /// piece finds its unit in one lookup, so a document of many identical headings does not cost the
    /// square of their number.
    /// </summary>
    private sealed class LostUnits
    {
        private readonly Dictionary<string, Queue<UnitRow>> _byPath;
        private readonly Dictionary<(string Path, string Body), Queue<UnitRow>> _byText;
        private readonly HashSet<string> _taken = new(StringComparer.Ordinal);

        public LostUnits(IEnumerable<UnitRow> removed)
        {
            var ordered = removed.OrderBy(u => u.Ordinal).ThenBy(u => u.Id, StringComparer.Ordinal).ToList();
            _byPath = ordered.GroupBy(u => u.HeadingPath, StringComparer.Ordinal).ToDictionary(g => g.Key, g => new Queue<UnitRow>(g), StringComparer.Ordinal);
            _byText = ordered.GroupBy(u => (u.HeadingPath, u.BodyHash)).ToDictionary(g => g.Key, g => new Queue<UnitRow>(g));
        }

        /// <summary>The unit to revive at a heading path for a piece of this text, or null when the document lost none there.</summary>
        public UnitRow? Take(string path, string bodyHash) =>
            First(_byText.GetValueOrDefault((path, bodyHash))) ?? First(_byPath.GetValueOrDefault(path));

        private UnitRow? First(Queue<UnitRow>? queue)
        {
            while (queue is { Count: > 0 })
            {
                var unit = queue.Dequeue();
                if (_taken.Add(unit.Id))
                    return unit;
            }
            return null;
        }
    }
}
