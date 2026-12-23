namespace ProductStore.Api.Models;

public class Country
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Currency { get; set; } = "KMF";
    public string Symbol { get; set; } = "KMF";

    // Catalogue prices are stored in KMF only. One unit of this currency is worth KmfPerUnit KMF,
    // so the shop can divide instead of keeping a second price column that drifts from the rate.
    public decimal KmfPerUnit { get; set; } = 1m;
    public int Decimals { get; set; }
    public string? DialCode { get; set; }
    public bool Enabled { get; set; } = true;
    public bool IsDefault { get; set; }
    public int SortOrder { get; set; }
}
