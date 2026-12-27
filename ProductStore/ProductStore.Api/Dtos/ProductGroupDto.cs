namespace productStore.Api.Dtos;

public record ProductGroupDto(
    Guid Id, string Name, Guid GenreId, string? Genre, string? Description, int ModelsCount);

public record ProductGroupInputDto(
    string Name, Guid GenreId, string? Description, List<GroupModelInputDto>? Models = null);

/// <summary>A model typed straight into the product form, before it exists on its own.</summary>
public record GroupModelInputDto(
    string Model, Guid ColorId, Guid SizeId, decimal Price,
    DateOnly? ReleaseDate, string? ImageUrl, string? Description);
