using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using productStore.Api.Data;
using ProductStore.Api.Dtos;
using ProductStore.Api.Models;

namespace ProductStore.Api.Endpoints;

public static class ProductsEndpoints
{
    const string GetProductEndpointName = "GetProduct";
    public const int MaxDescriptionLength = 2000;

    public static void MapProductsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/products");

        //GET/Products
       group.MapGet("/", async (ProductStoreContext dbContext, CancellationToken cancellationToken) =>
{
    var items = await dbContext.Products
        .AsNoTracking()
        .Select(product => new ProductSummaryDto(
            product.Id,
            product.Model,
            product.genre!.Name,
            product.Size!.Name,
            product.Color!.Name,
            product.Price,
            product.ReleaseDate,
            product.ImageUrl,
            product.GenreId,
            product.ColorId,
            product.SizeId,
            product.Material == null ? null : product.Material.Name,
            product.Description,
            product.MaterialId,
            product.ProductGroup == null ? null : product.ProductGroup.Name,
            product.ProductGroupId))
        .ToListAsync(cancellationToken);
    return Results.Ok(items);
});



        //Get Product by ID 

        group.MapGet("/{id}", async (Guid id, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var Product = await dbContext.Products
                .Include(product => product.genre)
                .Include(product => product.Color)
                .Include(product => product.Size)
                .Include(product => product.Material)
                .Include(product => product.ProductGroup)
                .FirstOrDefaultAsync(product => product.Id == id, cancellationToken);

            return Product is not null ? Results.Ok(
                new
                {
                    Id = Product.Id,
                    Model = Product.Model,
                    GenreId = Product.GenreId,
                    SizeId = Product.SizeId,
                    ColorId = Product.ColorId,
                    Price = Product.Price,
                    ReleaseDate = Product.ReleaseDate,
                    ImageUrl = Product.ImageUrl,
                    Description = Product.Description,
                    MaterialId = Product.MaterialId,
                    Genre = Product.genre?.Name,
                    Color = Product.Color?.Name,
                    Size = Product.Size?.Name,
                    Material = Product.Material?.Name,
                    Product = Product.ProductGroup?.Name,
                    ProductGroupId = Product.ProductGroupId
                })
                : Results.NotFound();
        }).WithName(GetProductEndpointName);

        //POST/Product
        group.MapPost("/", async (CreateProductDto newProduct, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var error = await ValidateDetailsAsync(dbContext, newProduct.Description, newProduct.MaterialId, cancellationToken);
            if (error is not null) return Results.BadRequest(error);
            var (groupError, groupId, genreId) = await ResolveGroupAsync(
                dbContext, newProduct.ProductGroupId, newProduct.GenreId, cancellationToken);
            if (groupError is not null) return Results.BadRequest(groupError);

            Product Product = new()
            {
                Model = newProduct.Model,
                GenreId = genreId,
                ProductGroupId = groupId,
                SizeId = newProduct.SizeId,
                ColorId = newProduct.ColorId,
                Price = newProduct.Price,
                ReleaseDate = newProduct.ReleaseDate,ImageUrl = newProduct.ImageUrl,
                Description = Trimmed(newProduct.Description),
                MaterialId = newProduct.MaterialId
            };
            dbContext.Products.Add(Product);
            await dbContext.SaveChangesAsync(cancellationToken);

            ProductDtoDetails productDto = new(
                Product.Id,
                Product.Model,
                Product.GenreId,
                Product.ColorId,
                Product.SizeId,
                Product.Price,
                Product.ReleaseDate,
                Product.ImageUrl,
                Product.Description,
                Product.MaterialId
            );


            return Results.CreatedAtRoute(GetProductEndpointName, new { id = productDto.Id }, productDto);
        });

        //PUT/Products/1
        group.MapPut("/{id}", async (Guid id, UpdateProductDto updatedProduct, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            var ExistingProduct = await dbContext.Products.FindAsync([id], cancellationToken);
            if (ExistingProduct is null)
            {
                return Results.NotFound();
            }
            var error = await ValidateDetailsAsync(dbContext, updatedProduct.Description, updatedProduct.MaterialId, cancellationToken);
            if (error is not null) return Results.BadRequest(error);
            var (groupError, groupId, genreId) = await ResolveGroupAsync(
                dbContext, updatedProduct.ProductGroupId, updatedProduct.GenreId, cancellationToken);
            if (groupError is not null) return Results.BadRequest(groupError);

            ExistingProduct.Model = updatedProduct.Model;
            ExistingProduct.GenreId = genreId;
            ExistingProduct.ProductGroupId = groupId;
            ExistingProduct.SizeId = updatedProduct.SizeId;
            ExistingProduct.ColorId = updatedProduct.ColorId;
            ExistingProduct.Price = updatedProduct.Price;
            ExistingProduct.ReleaseDate = updatedProduct.ReleaseDate;
            ExistingProduct.ImageUrl=updatedProduct.ImageUrl;
            ExistingProduct.Description = Trimmed(updatedProduct.Description);
            ExistingProduct.MaterialId = updatedProduct.MaterialId;
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        //DELETE/Products/1
        group.MapDelete("/{id}", async (Guid id, ProductStoreContext dbContext, CancellationToken cancellationToken) =>
        {
            await dbContext.Products
                                .Where(product => product.Id == id)
                                .ExecuteDeleteAsync(cancellationToken);
            return Results.NoContent();


        });
    }

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// A model under a product always carries that product's category, so the two can never disagree.
    private static async Task<(string? Error, Guid? GroupId, Guid GenreId)> ResolveGroupAsync(
        ProductStoreContext dbContext, Guid? groupId, Guid genreId, CancellationToken cancellationToken)
    {
        if (groupId is not Guid id) return (null, null, genreId);
        var product = await dbContext.ProductGroups.FindAsync([id], cancellationToken);
        if (product is null)
            return ("That product no longer exists. Pick another one or leave it empty.", null, genreId);
        return (null, id, product.GenreId);
    }

    private static async Task<string?> ValidateDetailsAsync(
        ProductStoreContext dbContext, string? description, Guid? materialId, CancellationToken cancellationToken)
    {
        if ((description ?? "").Trim().Length > MaxDescriptionLength)
            return $"The description is too long ({MaxDescriptionLength} characters max).";
        if (materialId is Guid id && !await dbContext.Materials.AnyAsync(material => material.Id == id, cancellationToken))
            return "The selected material no longer exists. Pick another one or leave it empty.";
        return null;
    }
}

