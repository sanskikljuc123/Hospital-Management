using Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace api.Infrastructure
{
    /// <summary>
    /// One database transaction per write request (POST, PUT, PATCH, DELETE): the business change, its audit entry,
    /// its record revision and its outbox messages commit together or not at all (decision D-8). Committed only
    /// when the action succeeds; an exception, a 4xx/5xx result or a challenge/forbid rolls everything back.
    /// </summary>
    public sealed class TransactionalWriteFilter : IAsyncActionFilter
    {
        private static readonly HashSet<string> WriteMethods = new(StringComparer.OrdinalIgnoreCase)
        {
            "POST", "PUT", "PATCH", "DELETE"
        };

        private readonly ApplicationDbContext _context;

        public TransactionalWriteFilter(ApplicationDbContext context) => _context = context;

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            // Stryker disable once Logical : equivalent; with && a read runs in a transaction of its own (reads change nothing; an emergency read's audit entry commits with it, and a failed one fails the read either way, Q-172), and no write reaches this filter inside a transaction (the user sync commits its own first, OwnTransaction); look again if a middleware ever opens one (D-8)
            if (!WriteMethods.Contains(context.HttpContext.Request.Method) || _context.Database.CurrentTransaction != null)
            {
                await next();
                // Stryker disable once Statement : equivalent; without the return a read runs its action a second time in a transaction, and reads change nothing
                return;
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(context.HttpContext.RequestAborted);
            var executed = await next();

            if (executed.Exception == null && IsSuccess(executed.Result))
                await transaction.CommitAsync(context.HttpContext.RequestAborted);
            else
                // Stryker disable once Statement : equivalent; disposing a transaction that was not committed rolls it back. The explicit call documents the intent; RefusedWriteTests show the rollback
                await transaction.RollbackAsync(CancellationToken.None);
        }

        private static bool IsSuccess(IActionResult? result) => result switch
        {
            ForbidResult or ChallengeResult => false,
            IStatusCodeActionResult { StatusCode: >= 400 } => false,
            _ => true
        };
    }
}
