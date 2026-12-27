public record UpdateProductDto(string Model, Guid GenreId, Guid ColorId, Guid SizeId,
    decimal Price, DateOnly ReleaseDate, string? ImageUrl, string? Description = null,
    Guid? MaterialId = null, Guid? ProductGroupId = null);
