using System.Net;
using System.Net.Http.Json;
using productStore.Api.Dtos;
using Xunit;

namespace ProductStore.IntegrationTests;

public sealed class ProductGroupTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private sealed record Row(Guid Id, string Model, string? Genre, Guid GenreId, Guid? ProductGroupId, string? Product);

    [Fact]
    public async Task The_owner_files_models_under_a_product_and_the_category_follows_it()
    {
        var created = await Send(HttpMethod.Post, "/product-groups", "Owner",
            new { name = "Pearl bracelet", genreId = ApiFixture.GenreId, description = "Freshwater pearls" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var group = await created.Content.ReadFromJsonAsync<ProductGroupDto>();
        Assert.NotNull(group);
        Assert.Equal("Bracelet", group!.Genre);
        Assert.Equal(0, group.ModelsCount);

        // The form still sends a category, but a filed model always takes the one its product belongs to.
        var model = await Send(HttpMethod.Post, "/products", "Owner", new
        {
            model = "Pearl white", genreId = ApiFixture.OtherGenreId, colorId = ApiFixture.ColorId,
            sizeId = ApiFixture.SizeId, price = 5000, releaseDate = "2026-12-01",
            imageUrl = (string?)null, productGroupId = group.Id
        });
        Assert.Equal(HttpStatusCode.Created, model.StatusCode);
        Assert.Equal("Bracelet", (await FiledModel(group.Id))!.Genre);
        Assert.Equal("Pearl bracelet", (await FiledModel(group.Id))!.Product);

        Assert.Equal(1, (await (await Read("/product-groups")).Content
            .ReadFromJsonAsync<List<ProductGroupDto>>())!.Single(p => p.Id == group.Id).ModelsCount);

        // Moving the product to another category moves its models with it.
        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Put, $"/product-groups/{group.Id}", "Owner",
                new { name = "Pearl bracelet", genreId = ApiFixture.OtherGenreId, description = (string?)null })).StatusCode);
        Assert.Equal("Necklace", (await FiledModel(group.Id))!.Genre);

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/product-groups", "Owner",
            new { name = "pearl BRACELET", genreId = ApiFixture.OtherGenreId, description = (string?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/product-groups", "Owner",
            new { name = "Loose product", genreId = Guid.NewGuid(), description = (string?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/products", "Owner", new
        {
            model = "Ghost", genreId = ApiFixture.GenreId, colorId = ApiFixture.ColorId,
            sizeId = ApiFixture.SizeId, price = 1000, releaseDate = "2026-12-01",
            imageUrl = (string?)null, productGroupId = Guid.NewGuid()
        })).StatusCode);

        // A product that still holds models cannot disappear with them.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Delete, $"/product-groups/{group.Id}", "Owner", null)).StatusCode);

        // A model the owner leaves unfiled keeps the category he typed.
        await Send(HttpMethod.Post, "/products", "Owner", new
        {
            model = "Standalone", genreId = ApiFixture.GenreId, colorId = ApiFixture.ColorId,
            sizeId = ApiFixture.SizeId, price = 1500, releaseDate = "2026-12-01", imageUrl = (string?)null
        });
        var standalone = (await (await Read("/products")).Content
            .ReadFromJsonAsync<List<Row>>())!.Single(m => m.Model == "Standalone");
        Assert.Null(standalone.ProductGroupId);
        Assert.Equal("Bracelet", standalone.Genre);

        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Delete, $"/products/{standalone.Id}", "Owner", null)).StatusCode);

        // Only once its last model is gone can the product itself be removed.
        var filed = await FiledModel(group.Id);
        Assert.NotNull(filed);
        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Delete, $"/products/{filed!.Id}", "Owner", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Delete, $"/product-groups/{group.Id}", "Owner", null)).StatusCode);
        Assert.DoesNotContain(group.Id, (await (await Read("/product-groups")).Content
            .ReadFromJsonAsync<List<ProductGroupDto>>())!.Select(p => p.Id));
    }

    [Fact]
    public async Task A_product_can_be_created_with_its_models_already_inside()
    {
        var created = await Send(HttpMethod.Post, "/product-groups", "Owner", new
        {
            name = "Charm set", genreId = ApiFixture.GenreId, description = (string?)null,
            models = new object[]
            {
                new
                {
                    model = "Charm silver", colorId = ApiFixture.ColorId, sizeId = ApiFixture.SizeId,
                    price = 4000, releaseDate = "2026-12-05", imageUrl = (string?)null, description = (string?)null
                },
                new
                {
                    model = "Charm gold", colorId = ApiFixture.ColorId, sizeId = ApiFixture.SizeId,
                    price = 6000, releaseDate = (string?)null, imageUrl = (string?)null, description = (string?)null
                }
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var group = await created.Content.ReadFromJsonAsync<ProductGroupDto>();
        Assert.NotNull(group);
        Assert.Equal(2, group!.ModelsCount);

        var models = await ModelsOf(group.Id);
        Assert.Equal(new[] { "Charm gold", "Charm silver" }, models.Select(model => model.Model));
        Assert.All(models, model => Assert.Equal("Bracelet", model.Genre));

        // A model the shop cannot price must not leave a half-created product behind.
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/product-groups", "Owner", new
        {
            name = "Ghost set", genreId = ApiFixture.GenreId,
            models = new object[]
            {
                new
                {
                    model = "Ghost", colorId = Guid.NewGuid(), sizeId = ApiFixture.SizeId,
                    price = 1000, releaseDate = "2026-12-05", imageUrl = (string?)null, description = (string?)null
                }
            }
        })).StatusCode);
        Assert.DoesNotContain("Ghost set", (await (await Read("/product-groups")).Content
            .ReadFromJsonAsync<List<ProductGroupDto>>())!.Select(product => product.Name));

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, "/product-groups", "Owner", new
        {
            name = "Twin set", genreId = ApiFixture.GenreId,
            models = new object[]
            {
                new
                {
                    model = "Same", colorId = ApiFixture.ColorId, sizeId = ApiFixture.SizeId,
                    price = 1000, releaseDate = "2026-12-05", imageUrl = (string?)null, description = (string?)null
                },
                new
                {
                    model = "same", colorId = ApiFixture.ColorId, sizeId = ApiFixture.SizeId,
                    price = 2000, releaseDate = "2026-12-05", imageUrl = (string?)null, description = (string?)null
                }
            }
        })).StatusCode);

        foreach (var model in models)
        {
            Assert.Equal(HttpStatusCode.NoContent,
                (await Send(HttpMethod.Delete, $"/products/{model.Id}", "Owner", null)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Delete, $"/product-groups/{group.Id}", "Owner", null)).StatusCode);
    }

    [Fact]
    public async Task Staff_cannot_organise_the_catalogue()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, "/product-groups", "Viewer",
            new { name = "Hidden", genreId = ApiFixture.GenreId, description = (string?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Read("/product-groups")).StatusCode);
    }

    private async Task<List<Row>> ModelsOf(Guid groupId) => (await (await Read("/products")).Content
        .ReadFromJsonAsync<List<Row>>())!.Where(model => model.ProductGroupId == groupId).ToList();

    private async Task<Row?> FiledModel(Guid groupId) => (await (await Read("/products")).Content
        .ReadFromJsonAsync<List<Row>>())!.FirstOrDefault(model => model.ProductGroupId == groupId);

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
