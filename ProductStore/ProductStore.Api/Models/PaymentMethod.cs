namespace ProductStore.Api.Models;

public class PaymentMethod
{
    public Guid Id { get; set; }
    public Guid CountryId { get; set; }
    public Country? Country { get; set; }
    public string Name { get; set; } = "";
    public string? Number { get; set; }
    public string? Instructions { get; set; }
    public bool Enabled { get; set; } = true;
    public int SortOrder { get; set; }
}
