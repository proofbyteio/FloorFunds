using Npgsql;

namespace Admin.Api;

/// <summary>
/// Marks replaced fees inactive: once when the API starts, then once an hour.
/// The rule lives in the database (auth.retire_replaced_fees); this only decides when to call it.
/// Nothing depends on it running: the fee lookup and the fee grid both leave replaced fees out by the
/// same rule, so a missed run changes no charge and the next run catches up. It never stops the API:
/// a failed run is logged and tried again at the next hour.
/// </summary>
public sealed class FeeTidyJob(NpgsqlDataSource db, TimeProvider clock, ILogger<FeeTidyJob> log) : BackgroundService
{
    internal static readonly TimeSpan Every = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Yield first so a slow database never holds up the API's start.
        await Task.Yield();
        using var timer = new PeriodicTimer(Every, clock);
        do
        {
            await RunOnceAsync(stoppingToken);
        }
        while (await NextTickAsync(timer, stoppingToken));
    }

    static async Task<bool> NextTickAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>One run. Returns how many fees were marked inactive, or null when the run failed.</summary>
    internal async Task<int?> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var c = await db.OpenConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand("SELECT auth.retire_replaced_fees()", c);
            var count = (int)(await cmd.ExecuteScalarAsync(ct))!;
            if (count > 0) log.LogInformation("fee tidy-up: {Count} replaced fee(s) marked inactive", count);
            return count;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception e)
        {
            // The type only: an exception message could carry a connection string.
            log.LogWarning("fee tidy-up failed ({Error}); it runs again in an hour", e is PostgresException p ? "database " + p.SqlState : e.GetType().Name);
            return null;
        }
    }
}
