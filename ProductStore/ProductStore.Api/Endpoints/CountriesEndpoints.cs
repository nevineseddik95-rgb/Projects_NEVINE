using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;
using productStore.Api.Dtos;
using ProductStore.Api.Models;

namespace productStore.Api.Endpoints;

public static class CountriesEndpoints
{
    public const int MaxNameLength = 60;
    public const string BaseCurrency = "KMF";

    public static void MapCountriesEndpPoints(this WebApplication application)
    {
        var group = application.MapGroup("/countries");

        group.MapGet("/", async (ProductStoreContext dbContext, CancellationToken cancellationToken) =>
            await dbContext.Countries
                .AsNoTracking()
                .OrderBy(country => country.SortOrder)
                .ThenBy(country => country.Name)
                .Select(country => new CountryDto(
                    country.Id, country.Name, country.Currency, country.Symbol, country.KmfPerUnit,
                    country.Decimals, country.DialCode, country.Enabled, country.IsDefault, country.SortOrder))
                .ToListAsync(cancellationToken));

        group.MapPost("/", async (CountryInputDto input, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var error = await ValidateAsync(dbContext, input, null, cancellationToken);
            if (error is not null) return Results.BadRequest(error);

            var country = ToEntity(input);
            if (country.IsDefault) await ClearOtherDefaultsAsync(dbContext, null, cancellationToken);
            dbContext.Countries.Add(country);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Created($"/countries/{country.Id}", ToDto(country));
        }).RequireAuthorization("Owner");

        group.MapPut("/{id}", async (Guid id, CountryInputDto input, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var country = await dbContext.Countries.FindAsync([id], cancellationToken);
            if (country is null) return Results.NotFound();
            var error = await ValidateAsync(dbContext, input, id, cancellationToken);
            if (error is not null) return Results.BadRequest(error);

            var updated = ToEntity(input);
            if (updated.IsDefault) await ClearOtherDefaultsAsync(dbContext, id, cancellationToken);
            country.Name = updated.Name;
            country.Currency = updated.Currency;
            country.Symbol = updated.Symbol;
            country.KmfPerUnit = updated.KmfPerUnit;
            country.Decimals = updated.Decimals;
            country.DialCode = updated.DialCode;
            country.Enabled = updated.Enabled;
            country.IsDefault = updated.IsDefault;
            country.SortOrder = updated.SortOrder;
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization("Owner");

        // The shop must always have somewhere to send an order, so the last live country stays on.
        group.MapDelete("/{id}", async (Guid id, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var country = await dbContext.Countries.FindAsync([id], cancellationToken);
            if (country is null) return Results.NotFound();
            if (country.Enabled && await dbContext.Countries.CountAsync(c => c.Enabled, cancellationToken) <= 1)
                return Results.BadRequest("Keep at least one enabled country before deleting this one.");

            await dbContext.PaymentMethods
                .Where(method => method.CountryId == id)
                .ExecuteDeleteAsync(cancellationToken);
            await dbContext.Countries
                .Where(c => c.Id == id)
                .ExecuteDeleteAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization("Owner");
    }

    private static Country ToEntity(CountryInputDto input) => new()
    {
        Name = input.Name.Trim(),
        Currency = input.Currency.Trim().ToUpperInvariant(),
        Symbol = input.Symbol.Trim(),
        KmfPerUnit = decimal.Round(input.KmfPerUnit, 4, MidpointRounding.AwayFromZero),
        Decimals = input.Decimals,
        DialCode = string.IsNullOrWhiteSpace(input.DialCode) ? null : input.DialCode.Trim(),
        Enabled = input.Enabled,
        IsDefault = input.IsDefault,
        SortOrder = input.SortOrder
    };

    private static CountryDto ToDto(Country country) => new(
        country.Id, country.Name, country.Currency, country.Symbol, country.KmfPerUnit,
        country.Decimals, country.DialCode, country.Enabled, country.IsDefault, country.SortOrder);

    private static async Task<string?> ValidateAsync(
        ProductStoreContext dbContext, CountryInputDto input, Guid? id, CancellationToken cancellationToken)
    {
        var name = (input.Name ?? "").Trim();
        if (name.Length == 0) return "Enter a country name.";
        if (name.Length > MaxNameLength) return $"The country name is too long ({MaxNameLength} characters max).";
        if (await dbContext.Countries.AnyAsync(
                country => country.Id != id && country.Name.ToLower() == name.ToLower(), cancellationToken))
            return "This country is already in the list.";

        var currency = (input.Currency ?? "").Trim().ToUpperInvariant();
        if (currency.Length is < 3 or > 5 || !currency.All(char.IsLetter))
            return "Use the currency code from your bank, for example KMF, EUR or MGA.";
        var symbol = (input.Symbol ?? "").Trim();
        if (symbol.Length == 0) return "Enter the symbol shown next to the price, for example € or Ar.";
        if (symbol.Length > 6) return "The currency symbol is too long (6 characters max).";
        if (currency == BaseCurrency && input.KmfPerUnit != 1m)
            return "The Comorian franc is the shop currency, so its rate stays at 1.";
        if (input.KmfPerUnit <= 0 || input.KmfPerUnit > 1_000_000m)
            return "Enter how many KMF one unit of this currency is worth, for example 260 for 1 EUR.";
        if (input.Decimals is < 0 or > 2) return "Prices can show 0, 1 or 2 decimal places.";
        if ((input.DialCode ?? "").Trim().Length > 8) return "The phone code is too long, for example +269.";
        return null;
    }

    private static async Task ClearOtherDefaultsAsync(ProductStoreContext dbContext, Guid? keep, CancellationToken cancellationToken)
    {
        var others = await dbContext.Countries.Where(country => country.Id != keep && country.IsDefault)
            .ToListAsync(cancellationToken);
        foreach (var other in others) other.IsDefault = false;
    }
}
