using System.Net;
using System.Net.Http.Json;
using productStore.Api.Dtos;
using Xunit;

namespace ProductStore.IntegrationTests;

public sealed class CountryTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private sealed record Placed(
        string Reference, string Method, string? Country, string? Currency, string? Symbol,
        decimal Total, decimal? TotalInCurrency, decimal? DepositInCurrency,
        string? MvolaNumber, string? Instructions);

    [Fact]
    public async Task A_shopper_sees_prices_in_their_currency_and_pays_with_a_local_method()
    {
        var comoros = await CreateCountry("Comoros", "KMF", "KMF", 1, 0, "+269", isDefault: true);
        var mayotte = await CreateCountry("Mayotte", "EUR", "€", 250, 2, "+262");

        // The shop owes money in KMF, so the franc itself must never be re-rated.
        var reRated = await Send(HttpMethod.Post, "/countries", "Owner", new
        {
            name = "French Comoros", currency = "KMF", symbol = "KMF", kmfPerUnit = 300,
            decimals = 0, dialCode = "+269", enabled = true, isDefault = false, sortOrder = 2
        });
        Assert.Equal(HttpStatusCode.BadRequest, reRated.StatusCode);

        Assert.Equal(HttpStatusCode.Created,
            (await Send(HttpMethod.Post, "/payment-methods", "Owner", new
            {
                countryId = mayotte.Id,
                name = "Orange Money",
                number = "0700112233",
                instructions = "Dial #144# and send to {number}.",
                enabled = true,
                sortOrder = 0
            })).StatusCode);
        var duplicate = await Send(HttpMethod.Post, "/payment-methods", "Owner", new
        {
            countryId = mayotte.Id, name = "orange money", number = "0700999999",
            instructions = (string?)null, enabled = true, sortOrder = 1
        });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        var listed = (await (await Read("/payment-methods")).Content.ReadFromJsonAsync<List<PaymentMethodDto>>())!;
        var orange = Assert.Single(listed, method => method.Name == "Orange Money");

        var placed = await Send(HttpMethod.Post, "/checkout", null, new
        {
            fullName = "Amina Ali",
            email = "amina@example.test",
            phone = "+262 690 112233",
            deliveryAddress = "12 rue de Coeurfala, Mamoudzou",
            depositAmount = 5000,
            paymentMethodId = orange.Id,
            items = new[] { new { productId = ApiFixture.ProductId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.OK, placed.StatusCode);
        var order = await placed.Content.ReadFromJsonAsync<Placed>();
        Assert.NotNull(order);
        // 12 500 KMF shown at 250 KMF per euro, and the deposit keeps its own 40% floor.
        Assert.Equal("Orange Money", order!.Method);
        Assert.Equal("Mayotte", order.Country);
        Assert.Equal("EUR", order.Currency);
        Assert.Equal(50m, order.TotalInCurrency!.Value);
        Assert.Equal(20m, order.DepositInCurrency!.Value);
        Assert.Equal(12500m, order.Total);
        Assert.Equal("0700112233", order.MvolaNumber);
        Assert.Equal("Dial #144# and send to 0700112233.", order.Instructions);

        // A method the owner left blank must stay blank instead of borrowing the MVola wording.
        var createdCash = await Send(HttpMethod.Post, "/payment-methods", "Owner", new
        {
            countryId = mayotte.Id, name = "Cash on delivery", number = (string?)null,
            instructions = (string?)null, enabled = true, sortOrder = 1
        });
        Assert.Equal(HttpStatusCode.Created, createdCash.StatusCode);
        var cash = await createdCash.Content.ReadFromJsonAsync<PaymentMethodDto>();
        Assert.NotNull(cash);
        var onDelivery = await Send(HttpMethod.Post, "/checkout", null, new
        {
            fullName = "Amina Ali",
            email = "amina@example.test",
            phone = "+262 690 112233",
            deliveryAddress = "12 rue de Coeurfala, Mamoudzou",
            depositAmount = 5000,
            paymentMethodId = cash!.Id,
            items = new[] { new { productId = ApiFixture.ProductId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.OK, onDelivery.StatusCode);
        var cashOrder = await onDelivery.Content.ReadFromJsonAsync<Placed>();
        Assert.NotNull(cashOrder);
        Assert.Equal("Cash on delivery", cashOrder!.Method);
        Assert.Equal("", cashOrder.Instructions);
        Assert.Null(cashOrder.MvolaNumber);

        // A method cannot be borrowed from another country.
        var mismatch = await Send(HttpMethod.Post, "/checkout", null, new
        {
            fullName = "Amina Ali",
            email = "amina@example.test",
            phone = "+262 690 112233",
            deliveryAddress = "12 rue de Coeurfala, Mamoudzou",
            depositAmount = 5000,
            countryId = comoros.Id,
            paymentMethodId = orange.Id,
            items = new[] { new { productId = ApiFixture.ProductId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);

        // Turning the method off sends the shopper back to the list instead of a dead payment page.
        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Put, $"/payment-methods/{orange.Id}", "Owner", new
            {
                countryId = mayotte.Id, name = "Orange Money", number = "0700112233",
                instructions = "Dial #144# and send to {number}.", enabled = false, sortOrder = 0
            })).StatusCode);
        var retired = await Send(HttpMethod.Post, "/checkout", null, new
        {
            fullName = "Amina Ali",
            email = "amina@example.test",
            phone = "+262 690 112233",
            deliveryAddress = "12 rue de Coeurfala, Mamoudzou",
            depositAmount = 5000,
            paymentMethodId = orange.Id,
            items = new[] { new { productId = ApiFixture.ProductId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, retired.StatusCode);

        // Only one country can be the one a first-time visitor is priced in.
        var countries = (await (await Read("/countries")).Content.ReadFromJsonAsync<List<CountryDto>>())!;
        Assert.Single(countries, country => country.IsDefault);
        Assert.Equal("Comoros", countries.Single(country => country.IsDefault).Name);

        // Deleting a country retires its payment methods with it.
        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Delete, $"/countries/{mayotte.Id}", "Owner", null)).StatusCode);
        Assert.Empty((await (await Read("/payment-methods")).Content.ReadFromJsonAsync<List<PaymentMethodDto>>())!);

        // The shop must keep somewhere to send orders.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Delete, $"/countries/{comoros.Id}", "Owner", null)).StatusCode);
    }

    [Fact]
    public async Task Staff_cannot_change_countries_or_their_payment_methods()
    {
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Send(HttpMethod.Post, "/countries", "Viewer", new
            {
                name = "Tanzania", currency = "TZS", symbol = "TSh", kmfPerUnit = 1.1m,
                decimals = 0, dialCode = "+255", enabled = true, isDefault = false, sortOrder = 1
            })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Send(HttpMethod.Post, "/payment-methods", "Viewer", new
            {
                countryId = Guid.NewGuid(), name = "M-Pesa", number = "0700000000",
                instructions = (string?)null, enabled = true, sortOrder = 0
            })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Read("/countries")).StatusCode);
    }

    private async Task<CountryDto> CreateCountry(
        string name, string currency, string symbol, decimal kmfPerUnit, int decimals, string? dialCode, bool isDefault = false)
    {
        var response = await Send(HttpMethod.Post, "/countries", "Owner", new
        {
            name, currency, symbol, kmfPerUnit, decimals, dialCode,
            enabled = true, isDefault, sortOrder = isDefault ? 0 : 1
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var country = await response.Content.ReadFromJsonAsync<CountryDto>();
        Assert.NotNull(country);
        return country!;
    }

    private async Task<HttpResponseMessage> Read(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await fixture.Client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? role, object? body)
    {
        using var request = new HttpRequestMessage(method, path);
        if (role is not null)
        {
            request.Headers.Add("X-Test-Role", role);
            request.Headers.Add("X-Test-Id", (role == "Owner" ? ApiFixture.OwnerId : ApiFixture.ViewerId).ToString());
        }
        if (body is not null) request.Content = JsonContent.Create(body);
        return await fixture.Client.SendAsync(request);
    }
}
