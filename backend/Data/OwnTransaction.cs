namespace Data
{
    /// <summary>
    /// Runs work in a transaction of its own unless the request already has one (<c>TransactionalWriteFilter</c>, D-8):
    /// committed when the work ends normally, rolled back when it throws. Used by the link at sign-in, which runs before
    /// that filter (RISK_REGISTER Q-105, R-093). It lives in the data layer, which G9 does not mutate: the in-memory
    /// database of the unit tests has no transactions, so its begin and commit are covered by the API tests (as Q-090).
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
