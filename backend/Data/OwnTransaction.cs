namespace Data
{
    /// <summary>
    /// Runs work in a transaction of its own unless the request already has one (<c>TransactionalWriteFilter</c>, D-8):
    /// committed when the work ends normally, rolled back when it throws. Used by the sign-in entry and the link at sign-in,
    /// which run before that filter (RISK_REGISTER Q-105, R-093, R-164). The in-memory database of the unit tests has no
    /// transactions, so its begin and commit are covered by the API tests (<c>RowLockingTests</c>), which G9 and the nightly
    /// run mutate it against (Q-143).
    /// </summary>
    public static class OwnTransaction
    {
        public static async Task InOwnTransactionAsync(this ApplicationDbContext context, Func<Task> work,
            CancellationToken cancellationToken)
        {
            await using var ownTransaction = context.Database.CurrentTransaction == null
                ? await context.Database.BeginTransactionAsync(cancellationToken)
                : null;
            await work();
            if (ownTransaction != null) await ownTransaction.CommitAsync(cancellationToken);
        }
    }
}
