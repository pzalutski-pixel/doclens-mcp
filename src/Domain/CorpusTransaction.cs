using System.Data;

namespace DocLensMcp.Domain;

/// <summary>
/// One atomic unit of work over the open corpus: commit it, or dispose it to roll back. It wraps the
/// driver's transaction so the code that writes the corpus never holds a SQLite type, not even
/// implicitly through <c>var</c>; it lives in Domain because Storage hands it out and the layers above use it.
/// </summary>
internal sealed class CorpusTransaction : IDisposable
{
    private readonly IDbTransaction _transaction;

    internal CorpusTransaction(IDbTransaction transaction)
    {
        _transaction = transaction;
    }

    /// <summary>Makes everything written since the transaction began permanent.</summary>
    public void Commit() => _transaction.Commit();

    /// <summary>Ends the transaction; without a commit, that is a rollback.</summary>
    public void Dispose() => _transaction.Dispose();
}
