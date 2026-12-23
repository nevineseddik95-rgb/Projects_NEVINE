using System.Net;
using System.Net.Http.Json;
using ProductStore.Api.Dtos;
using productStore.Api.Dtos;
using Xunit;

namespace ProductStore.IntegrationTests;

public sealed class CatalogTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private sealed record Row(Guid Id, string Model, string? Material, string? Description, Guid? MaterialId);

    [Fact]
    public async Task A_model_carries_its_material_and_description_until_the_owner_retires_them()
    {
        var created = await Send(HttpMethod.Post, "/materials", "Owner", new { name = "Rose gold plated" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var material = await created.Content.ReadFromJsonAsync<MaterialDto>();
        Assert.NotNull(material);

        // The filter list would show two chips for the same metal if a case-only duplicate got through.
        var duplicate = await Send(HttpMethod.Post, "/materials", "Owner", new { name = "rose gold plated" });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        var product = await Send(HttpMethod.Post, "/products", "Owner", new
        {
            model = "Detail Chain",
            genreId = ApiFixture.GenreId,
            colorId = ApiFixture.ColorId,
            sizeId = ApiFixture.SizeId,
            price = 8400,
            releaseDate = "2026-12-20",
            imageUrl = "/uploads/detail-chain.jpg",
            description = "  Chain with a lobster clasp, 45 cm.  ",
            materialId = material!.Id
        });
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);
        var saved = await product.Content.ReadFromJsonAsync<ProductDtoDetails>();
        Assert.NotNull(saved);
        Assert.Equal(material.Id, saved!.MaterialId);

        var rows = (await (await Read("/products/")).Content.ReadFromJsonAsync<List<Row>>())!;
        var listed = Assert.Single(rows, row => row.Id == saved.Id);
        Assert.Equal("Rose gold plated", listed.Material);
        Assert.Equal("Chain with a lobster clasp, 45 cm.", listed.Description);

        // Retiring a material must not remove the model the shop is still selling.
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/materials/{material.Id}", "Owner", null)).StatusCode);
        rows = (await (await Read("/products/")).Content.ReadFromJsonAsync<List<Row>>())!;
        listed = Assert.Single(rows, row => row.Id == saved.Id);
        Assert.Null(listed.Material);
        Assert.Null(listed.MaterialId);
        Assert.Equal("Detail Chain", listed.Model);

        var unknown = await Send(HttpMethod.Post, "/products", "Owner", new
        {
            model = "Ghost Chain",
            genreId = ApiFixture.GenreId,
            colorId = ApiFixture.ColorId,
            sizeId = ApiFixture.SizeId,
            price = 1000,
            releaseDate = "2026-12-20",
            imageUrl = (string?)null,
            description = "ok",
            materialId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        await Send(HttpMethod.Delete, $"/products/{saved.Id}", "Owner", null);
    }

    [Fact]
    public async Task Staff_cannot_add_materials_to_the_list()
    {
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Send(HttpMethod.Post, "/materials", "Viewer", new { name = "Titanium" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Read("/materials")).StatusCode);
    }

    private async Task<HttpResponseMessage> Read(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await fixture.Client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string role, object? body)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Test-Role", role);
        request.Headers.Add("X-Test-Id", (role == "Owner" ? ApiFixture.OwnerId : ApiFixture.ViewerId).ToString());
        if (body is not null) request.Content = JsonContent.Create(body);
        return await fixture.Client.SendAsync(request);
    }
}
