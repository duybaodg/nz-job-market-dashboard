using Application.Crawling;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

/// <summary>
/// Serialises the API and worker startup work (migrations + registry sync) with
/// a PostgreSQL session advisory lock. On a fresh deploy both processes start at
/// once and previously could both insert the same registry rows or race the
/// migration. The lock is released by the same session in <c>finally</c> and by
/// PostgreSQL automatically if the process dies.
/// </summary>
public static class DatabaseStartup
{
    /// <summary>Arbitrary stable key shared by the API and worker.</summary>
    public const long AdvisoryLockKey = 7_314_159_265L;

    public static async Task MigrateAndSyncAsync(
        ApplicationDbContext dbContext,
        ISourceRegistrySynchronizer synchronizer,
        IRegistryEventRecorder registryEventRecorder,
        CancellationToken cancellationToken)
    {
        // A schema migration can rewrite a multi-gigabyte table (Round 25
        // converts raw_job_pages.raw_html/markdown from text to bytea). The
        // provider's default 30-second command timeout aborts that rewrite and
        // rolls the whole migration back, so give startup work a generous
        // bound and restore the configured value afterwards.
        var previousCommandTimeout = dbContext.Database.GetCommandTimeout();
        dbContext.Database.SetCommandTimeout(TimeSpan.FromMinutes(30));

        if (!dbContext.Database.IsNpgsql())
        {
            // Unit-test / non-Postgres provider: nothing to serialise.
            try
            {
                await dbContext.Database.MigrateAsync(cancellationToken);
                await synchronizer.SyncAsync(cancellationToken);
                await registryEventRecorder.RecordAsync(cancellationToken);
            }
            finally
            {
                dbContext.Database.SetCommandTimeout(previousCommandTimeout);
            }

            return;
        }

        await dbContext.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_lock({0})",
                new object[] { AdvisoryLockKey },
                cancellationToken);

            await dbContext.Database.MigrateAsync(cancellationToken);
            await synchronizer.SyncAsync(cancellationToken);
            // Round 21: after the registry is in step, append only the state
            // changes observed since the last event. The first event for each
            // source is the migration's dated baseline; nothing earlier is
            // invented.
            await registryEventRecorder.RecordAsync(cancellationToken);
        }
        finally
        {
            try
            {
                await dbContext.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_unlock({0})",
                    new object[] { AdvisoryLockKey },
                    CancellationToken.None);
            }
            catch
            {
                // The connection close below releases the lock even if unlock fails.
            }

            await dbContext.Database.CloseConnectionAsync();
            dbContext.Database.SetCommandTimeout(previousCommandTimeout);
        }
    }
}
