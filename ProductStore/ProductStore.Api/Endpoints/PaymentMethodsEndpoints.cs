using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;
using productStore.Api.Dtos;
using ProductStore.Api.Models;

namespace productStore.Api.Endpoints;

public static class PaymentMethodsEndpoints
{
    public const int MaxNameLength = 60;
    public const int MaxNumberLength = 32;
    public const int MaxInstructionsLength = 600;

    public static void MapPaymentMethodsEndpPoints(this WebApplication application)
    {
        var group = application.MapGroup("/payment-methods");

        group.MapGet("/", async (ProductStoreContext dbContext, CancellationToken cancellationToken) =>
            await dbContext.PaymentMethods
                .AsNoTracking()
                .OrderBy(method => method.CountryId)
                .ThenBy(method => method.SortOrder)
                .ThenBy(method => method.Name)
                .Select(method => new PaymentMethodDto(
                    method.Id, method.CountryId, method.Name, method.Number,
                    method.Instructions, method.Enabled, method.SortOrder))
                .ToListAsync(cancellationToken));

        group.MapPost("/", async (PaymentMethodInputDto input, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var error = await ValidateAsync(dbContext, input, null, cancellationToken);
            if (error is not null) return Results.BadRequest(error);

            var method = ToEntity(input);
            dbContext.PaymentMethods.Add(method);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Created($"/payment-methods/{method.Id}", ToDto(method));
        }).RequireAuthorization("Owner");

        group.MapPut("/{id}", async (Guid id, PaymentMethodInputDto input, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var method = await dbContext.PaymentMethods.FindAsync([id], cancellationToken);
            if (method is null) return Results.NotFound();
            var error = await ValidateAsync(dbContext, input, id, cancellationToken);
            if (error is not null) return Results.BadRequest(error);

            var updated = ToEntity(input);
            method.CountryId = updated.CountryId;
            method.Name = updated.Name;
            method.Number = updated.Number;
            method.Instructions = updated.Instructions;
            method.Enabled = updated.Enabled;
            method.SortOrder = updated.SortOrder;
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization("Owner");

        // Orders keep the method name they were placed with, so removing one never rewrites history.
        group.MapDelete("/{id}", async (Guid id, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            await dbContext.PaymentMethods
                .Where(method => method.Id == id)
                .ExecuteDeleteAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization("Owner");
    }

    private static PaymentMethod ToEntity(PaymentMethodInputDto input) => new()
    {
        CountryId = input.CountryId,
        Name = input.Name.Trim(),
        Number = string.IsNullOrWhiteSpace(input.Number) ? null : input.Number.Trim(),
        Instructions = string.IsNullOrWhiteSpace(input.Instructions) ? null : input.Instructions.Trim(),
        Enabled = input.Enabled,
        SortOrder = input.SortOrder
    };

    private static PaymentMethodDto ToDto(PaymentMethod method) => new(
        method.Id, method.CountryId, method.Name, method.Number,
        method.Instructions, method.Enabled, method.SortOrder);

    private static async Task<string?> ValidateAsync(
        ProductStoreContext dbContext, PaymentMethodInputDto input, Guid? id, CancellationToken cancellationToken)
    {
        var name = (input.Name ?? "").Trim();
        if (name.Length == 0) return "Enter the name customers will pay with, for example MVola.";
        if (name.Length > MaxNameLength) return $"The payment method name is too long ({MaxNameLength} characters max).";
        if (!await dbContext.Countries.AnyAsync(country => country.Id == input.CountryId, cancellationToken))
            return "Pick the country this payment method belongs to.";
        if (await dbContext.PaymentMethods.AnyAsync(method =>
                method.Id != id && method.CountryId == input.CountryId && method.Name.ToLower() == name.ToLower(), cancellationToken))
            return "This country already has a method with that name.";
        if ((input.Number ?? "").Trim().Length > MaxNumberLength) return $"The account number is too long ({MaxNumberLength} characters max).";
        if ((input.Instructions ?? "").Trim().Length > MaxInstructionsLength)
            return $"The instructions are too long ({MaxInstructionsLength} characters max).";
        return null;
    }
}
