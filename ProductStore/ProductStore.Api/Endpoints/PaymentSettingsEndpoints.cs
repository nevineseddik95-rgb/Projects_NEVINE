using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;
using ProductStore.Api.Models;
using ProductStore.Api.Services;

namespace ProductStore.Api.Endpoints;

public record SavePaymentSettings(string? MVolaNumber, string? Instructions);

public static class PaymentSettingsEndpoints
{
    public static void MapPaymentSettingsEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/payment-settings").RequireAuthorization("Owner");

        g.MapGet("/", async (ProductStoreContext db, IConfiguration config, CancellationToken ct) =>
        {
            var view = await PaymentSettings.ResolveMVolaAsync(db, config, ct);
            var stored = await db.PaymentSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);
            return new { mvolaNumber = view.MVolaNumber, instructions = view.Instructions, source = stored is null ? "config" : "database" };
        });

        g.MapPut("/", async (SavePaymentSettings dto, ProductStoreContext db, IConfiguration config, CancellationToken ct) =>
        {
            var number = (dto.MVolaNumber ?? "").Trim();
            var digits = new string(number.Where(char.IsDigit).ToArray());
            if (digits.Length is < 8 or > 15) return Results.BadRequest("Enter a valid MVola number (8 to 15 digits).");
            if (number.Length > 32) return Results.BadRequest("The MVola number is too long.");
            var instructions = (dto.Instructions ?? "").Trim();
            if (instructions.Length > 600) return Results.BadRequest("The instructions are too long (600 characters max).");

            var setting = await db.PaymentSettings.FirstOrDefaultAsync(s => s.Id == 1, ct);
            if (setting is null)
            {
                setting = new PaymentSetting { Id = 1 };
                db.PaymentSettings.Add(setting);
            }
            setting.MVolaNumber = number;
            setting.Instructions = instructions;
            setting.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            var view = await PaymentSettings.ResolveMVolaAsync(db, config, ct);
            return Results.Ok(new { mvolaNumber = view.MVolaNumber, instructions = view.Instructions, source = "database" });
        });
    }
}
