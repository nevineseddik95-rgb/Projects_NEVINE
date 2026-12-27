namespace ProductStore.Api.Models;

/// <summary>The catalogue level between a category and the models a buyer sees: what the owner calls a product.</summary>
public class ProductGroup
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    public Guid GenreId { get; set; }
    public Genre? Genre { get; set; }
}
