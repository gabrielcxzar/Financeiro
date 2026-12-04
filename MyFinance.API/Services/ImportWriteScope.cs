using Microsoft.EntityFrameworkCore;
using MyFinance.API.Data;

namespace MyFinance.API.Services;

internal static class ImportWriteScope
{
    private const int AdvisoryLockNamespace = 0x46494E46;

    public static Task<T> RunAsync<T>(AppDbContext db, int userId, Func<Task<T>> write, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
            return write();

        var retry = false;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async cancellationToken =>
        {
            if (retry)
                db.ChangeTracker.Clear();
            retry = true;

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Upload, review and confirmation must observe a consistent state for this user's imports.
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockNamespace}, {userId})", cancellationToken);
            var result = await write();
            await transaction.CommitAsync(cancellationToken);
            return result;
        }, ct);
    }
}
