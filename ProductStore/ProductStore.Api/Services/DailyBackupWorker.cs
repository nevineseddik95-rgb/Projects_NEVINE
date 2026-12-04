using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;

namespace ProductStore.Api.Services;

public sealed class DailyBackupWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    ILogger<DailyBackupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The boot pass lets a restarted service catch up on a day it missed; SendOnBoot is the owner's manual test switch.
        await PassAsync(config.GetValue("Backup:SendOnBoot", false), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            await PassAsync(false, stoppingToken);
        }
    }

    private async Task PassAsync(bool fromBoot, CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ProductStoreContext>();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            if (!fromBoot && DateTime.UtcNow.Hour < DailyBackupService.HourUtc(config)) return;
            var existing = await db.BackupReports.AsNoTracking().SingleOrDefaultAsync(item => item.OnDate == today, ct);
            if (existing?.Status == "Sent") return;
            if (!fromBoot && existing is { Attempts: >= 8 }) return;
            await scope.ServiceProvider.GetRequiredService<DailyBackupService>().RunAsync(today, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // A backup failure must never take the API down with it.
            logger.LogError(error, "Daily backup pass failed.");
        }
    }
}
