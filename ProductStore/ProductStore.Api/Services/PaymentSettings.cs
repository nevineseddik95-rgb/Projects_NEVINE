using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;

namespace ProductStore.Api.Services;

public sealed record PaymentSettingsView(string MVolaNumber, string Instructions);

public static class PaymentSettings
{
    public const string NumberPlaceholder = "{number}";

    public static async Task<PaymentSettingsView> ResolveMVolaAsync(
        ProductStoreContext db, IConfiguration config, CancellationToken cancellationToken = default)
    {
        var stored = await db.PaymentSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, cancellationToken);
        var number = First(stored?.MVolaNumber) ?? First(config["Payment:MVolaNumber"]) ?? "";
        var template = First(stored?.Instructions) ?? First(config["Payment:Instructions:MVola"]) ?? "";
        return new PaymentSettingsView(number, number.Length > 0 ? template.Replace(NumberPlaceholder, number) : template);
    }

    public static string Render(string? instructions, string? number)
    {
        var text = (instructions ?? "").Trim();
        return string.IsNullOrWhiteSpace(number) ? text : text.Replace(NumberPlaceholder, number.Trim());
    }

    private static string? First(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
