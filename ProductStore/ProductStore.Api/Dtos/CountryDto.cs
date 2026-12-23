namespace productStore.Api.Dtos;

public record CountryDto(
    Guid Id, string Name, string Currency, string Symbol, decimal KmfPerUnit,
    int Decimals, string? DialCode, bool Enabled, bool IsDefault, int SortOrder);

public record CountryInputDto(
    string Name, string Currency, string Symbol, decimal KmfPerUnit,
    int Decimals, string? DialCode, bool Enabled, bool IsDefault, int SortOrder);

public record PaymentMethodDto(
    Guid Id, Guid CountryId, string Name, string? Number, string? Instructions,
    bool Enabled, int SortOrder);

public record PaymentMethodInputDto(
    Guid CountryId, string Name, string? Number, string? Instructions, bool Enabled, int SortOrder);
