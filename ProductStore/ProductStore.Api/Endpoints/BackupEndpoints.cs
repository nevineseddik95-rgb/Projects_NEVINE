using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;
using ProductStore.Api.Services;

namespace ProductStore.Api.Endpoints;

public static class BackupEndpoints
{
    public static void MapBackupEndpoints(this WebApplication app)
    {
        // "Owner" is this project's admin policy (see the admins, commissions and upload endpoints).
        var group = app.MapGroup("/backup").RequireAuthorization("Owner");

        group.MapGet("", async (ProductStoreContext db, IConfiguration config, CancellationToken ct) =>
        {
            var reports = await db.BackupReports.AsNoTracking().OrderByDescending(item => item.OnDate).Take(14).ToListAsync(ct);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var latest = reports.FirstOrDefault();
            return Results.Ok(new
            {
                recipient = DailyBackupService.Recipient(config),
                copyTo = DailyBackupService.CopyRecipient(config),
                hourUtc = DailyBackupService.HourUtc(config),
                enabled = config.GetValue("Backup:Enabled", true),
                todayStatus = latest is not null && latest.OnDate == today ? latest.Status : "Pending",
                reports = reports.Select(item => new
                {
                    item.OnDate, item.Status, item.Recipient, item.FileName, item.Rows, item.Bytes,
                    item.Attempts, item.LastError, item.CreatedAt, item.SentAt
                })
            });
        });

        group.MapPost("/run", async (BackupRunRequest? request, DailyBackupService backups, CancellationToken ct) =>
        {
            var declared = (request?.To ?? "").Trim();
            var copy = declared.Length > 0 ? EmailAddress.Normalize(declared) : "";
            if (declared.Length > 0 && copy.Length == 0) return Results.BadRequest("Enter a valid e-mail address.");
            var report = await backups.RunAsync(DateOnly.FromDateTime(DateTime.UtcNow), ct, copy.Length > 0 ? copy : null);
            return Results.Ok(new
            {
                report.Status, report.Recipient, report.FileName, report.Rows, report.Bytes, report.LastError,
                message = report.Status == "Sent"
                    ? $"Sauvegarde envoyée à {report.Recipient}" + (copy.Length > 0 && copy != report.Recipient ? $" et en copie à {copy}" : "") +
                      $" ({report.Rows} lignes, {report.Bytes / 1024 + 1} Ko)."
                    : $"L'envoi a échoué : {report.LastError}"
            });
        });
    }
}

public record BackupRunRequest(string? To);
