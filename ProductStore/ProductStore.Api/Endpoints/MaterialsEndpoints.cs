using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;
using productStore.Api.Dtos;
using ProductStore.Api.Models;

namespace productStore.Api.Endpoints;

public static class MaterialsEndpoints
{
    public const int MaxNameLength = 60;

    public static void MapMaterialsEndpPoints(this WebApplication application)
    {
        var group = application.MapGroup("/materials");

        group.MapGet("/", async (ProductStoreContext dbContext, CancellationToken cancellationToken) =>
            await dbContext.Materials
                .AsNoTracking()
                .OrderBy(material => material.Name)
                .Select(material => new MaterialDto(material.Id, material.Name))
                .ToListAsync(cancellationToken));

        group.MapPost("/", async (CreateMaterialDto newMaterial, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var error = await ValidateAsync(dbContext, newMaterial.Name, null, cancellationToken);
            if (error is not null) return Results.BadRequest(error);

            var material = new Material { Name = newMaterial.Name.Trim() };
            dbContext.Materials.Add(material);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Created($"/materials/{material.Id}", new MaterialDto(material.Id, material.Name));
        }).RequireAuthorization();

        group.MapPut("/{id}", async (Guid id, UpdateMaterialDto updatedMaterial, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var material = await dbContext.Materials.FindAsync([id], cancellationToken);
            if (material is null) return Results.NotFound();
            var error = await ValidateAsync(dbContext, updatedMaterial.Name, id, cancellationToken);
            if (error is not null) return Results.BadRequest(error);

            material.Name = updatedMaterial.Name.Trim();
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization();

        // A model keeps existing when its material is removed, so the catalogue never loses a product
        // because the owner cleaned up the list.
        group.MapDelete("/{id}", async (Guid id, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            await dbContext.Products
                .Where(product => product.MaterialId == id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(product => product.MaterialId, (Guid?)null), cancellationToken);
            await dbContext.Materials
                .Where(material => material.Id == id)
                .ExecuteDeleteAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization();
    }

    private static async Task<string?> ValidateAsync(
        ProductStoreContext dbContext, string? name, Guid? id, CancellationToken cancellationToken)
    {
        var value = (name ?? "").Trim();
        if (value.Length == 0) return "Enter a material name.";
        if (value.Length > MaxNameLength) return $"The material name is too long ({MaxNameLength} characters max).";
        if (await dbContext.Materials.AnyAsync(
                material => material.Id != id && material.Name.ToLower() == value.ToLower(), cancellationToken))
            return "This material already exists.";
        return null;
    }
}
