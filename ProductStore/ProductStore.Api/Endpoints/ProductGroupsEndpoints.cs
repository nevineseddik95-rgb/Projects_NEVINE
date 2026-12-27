using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;
using productStore.Api.Dtos;
using ProductStore.Api.Models;

namespace productStore.Api.Endpoints;

public static class ProductGroupsEndpoints
{
    public const int MaxNameLength = 80;
    public const int MaxDescriptionLength = 2000;
    public const int MaxModelsPerProduct = 30;

    public static void MapProductGroupsEndpPoints(this WebApplication application)
    {
        var group = application.MapGroup("/product-groups");

        group.MapGet("/", async (ProductStoreContext dbContext, CancellationToken cancellationToken) =>
            await dbContext.ProductGroups
                .AsNoTracking()
                .OrderBy(product => product.Genre!.Name)
                .ThenBy(product => product.Name)
                .Select(product => new ProductGroupDto(
                    product.Id, product.Name, product.GenreId, product.Genre!.Name, product.Description,
                    dbContext.Products.Count(model => model.ProductGroupId == product.Id)))
                .ToListAsync(cancellationToken));

        group.MapPost("/", async (ProductGroupInputDto input, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var error = await ValidateAsync(dbContext, input, null, cancellationToken);
            var models = (input.Models ?? []).Where(model => !string.IsNullOrWhiteSpace(model.Model)).ToList();
            error ??= await ValidateModelsAsync(dbContext, models, cancellationToken);
            if (error is not null) return Results.BadRequest(error);

            var created = new ProductGroup
            {
                Name = input.Name.Trim(),
                Description = Trimmed(input.Description),
                GenreId = input.GenreId
            };
            dbContext.ProductGroups.Add(created);
            // The models join the catalogue in the same step, under the category their product belongs to.
            foreach (var model in models)
            {
                dbContext.Products.Add(new Product
                {
                    Model = model.Model.Trim(),
                    GenreId = input.GenreId,
                    ProductGroup = created,
                    ColorId = model.ColorId,
                    SizeId = model.SizeId,
                    Price = model.Price,
                    ReleaseDate = model.ReleaseDate ?? DateOnly.FromDateTime(DateTime.Today),
                    ImageUrl = Trimmed(model.ImageUrl),
                    Description = Trimmed(model.Description)
                });
            }
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Created($"/product-groups/{created.Id}", await ToDtoAsync(dbContext, created, cancellationToken));
        }).RequireAuthorization("Owner");

        group.MapPut("/{id}", async (Guid id, ProductGroupInputDto input, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var product = await dbContext.ProductGroups.FindAsync([id], cancellationToken);
            if (product is null) return Results.NotFound();
            var error = await ValidateAsync(dbContext, input, id, cancellationToken);
            if (error is not null) return Results.BadRequest(error);

            product.Name = input.Name.Trim();
            product.Description = Trimmed(input.Description);
            // Moving a product to another category moves its models with it, which is what the owner expects.
            product.GenreId = input.GenreId;
            await dbContext.SaveChangesAsync(cancellationToken);
            await dbContext.Products.Where(model => model.ProductGroupId == id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.GenreId, input.GenreId), cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization("Owner");

        group.MapDelete("/{id}", async (Guid id, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var product = await dbContext.ProductGroups.FindAsync([id], cancellationToken);
            if (product is null) return Results.NotFound();

            var models = await dbContext.Products.CountAsync(model => model.ProductGroupId == id, cancellationToken);
            if (models > 0)
                return Results.BadRequest(
                    $"This product still has {models} model{(models == 1 ? "" : "s")}. Move or delete them first.");

            await dbContext.ProductGroups.Where(p => p.Id == id).ExecuteDeleteAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAuthorization("Owner");
    }

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<ProductGroupDto> ToDtoAsync(
        ProductStoreContext dbContext, ProductGroup product, CancellationToken cancellationToken)
    {
        var genre = await dbContext.Genres.FindAsync([product.GenreId], cancellationToken);
        var models = await dbContext.Products.CountAsync(m => m.ProductGroupId == product.Id, cancellationToken);
        return new ProductGroupDto(product.Id, product.Name, product.GenreId, genre?.Name, product.Description, models);
    }

    private static async Task<string?> ValidateModelsAsync(
        ProductStoreContext dbContext, List<GroupModelInputDto> models, CancellationToken cancellationToken)
    {
        if (models.Count == 0) return null;
        if (models.Count > MaxModelsPerProduct)
            return $"A product cannot hold more than {MaxModelsPerProduct} models.";
        if (models.Any(model => model.Model.Trim().Length > MaxNameLength))
            return $"The model name is too long ({MaxNameLength} characters max).";
        if (models.Any(model => (model.Description ?? "").Trim().Length > MaxDescriptionLength))
            return $"The description is too long ({MaxDescriptionLength} characters max).";
        if (models.GroupBy(model => model.Model.Trim(), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            return "Two models of this product share the same name.";
        if (models.Any(model => model.Price <= 0)) return "The price of every model must be greater than zero.";

        var colorIds = await dbContext.Colors.Select(color => color.Id).ToListAsync(cancellationToken);
        var sizeIds = await dbContext.Sizes.Select(size => size.Id).ToListAsync(cancellationToken);
        if (models.Any(model => !colorIds.Contains(model.ColorId) || !sizeIds.Contains(model.SizeId)))
            return "Choose the color and the size of every model.";
        return null;
    }

    private static async Task<string?> ValidateAsync(
        ProductStoreContext dbContext, ProductGroupInputDto input, Guid? id, CancellationToken cancellationToken)
    {
        var name = (input.Name ?? "").Trim();
        if (name.Length == 0) return "Give this product a name, for example Pearl bracelet.";
        if (name.Length > MaxNameLength) return $"The product name is too long ({MaxNameLength} characters max).";
        if (!await dbContext.Genres.AnyAsync(genre => genre.Id == input.GenreId, cancellationToken))
            return "Choose the category this product belongs to.";
        if (await dbContext.ProductGroups.AnyAsync(product =>
                product.Id != id && product.GenreId == input.GenreId &&
                product.Name.ToLower() == name.ToLower(), cancellationToken))
            return "This category already has a product with that name.";
        if ((input.Description ?? "").Trim().Length > MaxDescriptionLength)
            return $"The description is too long ({MaxDescriptionLength} characters max).";
        return null;
    }
}
