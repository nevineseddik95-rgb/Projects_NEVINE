using ProductStore.Api.Models;

namespace ProductStore.Api.Services;

public static class CurrencyConverter
{
    /// <summary>Turns a KMF amount into the currency a shopper was browsing in.</summary>
    public static decimal ToCurrency(decimal kmf, Country country) =>
        country.KmfPerUnit <= 0m
            ? decimal.Round(kmf, country.Decimals, MidpointRounding.AwayFromZero)
            : decimal.Round(kmf / country.KmfPerUnit, country.Decimals, MidpointRounding.AwayFromZero);
}
