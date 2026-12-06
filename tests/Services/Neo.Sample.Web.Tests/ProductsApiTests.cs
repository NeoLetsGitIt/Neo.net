using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Neo.Core.Paging;
using Neo.Sample.Application.Products;

namespace Neo.Sample.Web.Tests;

/// <summary>실제 파이프라인(미들웨어/DI/SQLite 메모리 DB)을 띄워 API 를 검증한다.</summary>
public class ProductsApiTests : IClassFixture<SampleFactory>
{
    private readonly HttpClient _client;

    public ProductsApiTests(SampleFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Create_get_change_price_and_delete()
    {
        var name = "테스트상품-" + Guid.NewGuid().ToString("N")[..8];

        var created = await _client.PostAsJsonAsync("/api/products", new { name, price = 1000, stock = 5 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var product = (await created.Content.ReadFromJsonAsync<ProductDto>())!;
        Assert.Equal(name, product.Name);

        var fetched = await _client.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}");
        Assert.Equal(1000m, fetched!.Price);

        var priced = await _client.PatchAsJsonAsync($"/api/products/{product.Id}/price", new { price = 1500 });
        Assert.Equal(HttpStatusCode.OK, priced.StatusCode);
        Assert.Equal(1500m, (await priced.Content.ReadFromJsonAsync<ProductDto>())!.Price);

        var deleted = await _client.DeleteAsync($"/api/products/{product.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var missing = await _client.GetAsync($"/api/products/{product.Id}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Invalid_input_returns_validation_problem()
    {
        var response = await _client.PostAsJsonAsync("/api/products", new { name = "", price = -1, stock = 0 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = doc.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("Name", out _));
        Assert.True(errors.TryGetProperty("Price", out _));
    }

    [Fact]
    public async Task Duplicate_name_returns_conflict()
    {
        var name = "중복-" + Guid.NewGuid().ToString("N")[..8];
        await _client.PostAsJsonAsync("/api/products", new { name, price = 1, stock = 1 });

        var second = await _client.PostAsJsonAsync("/api/products", new { name, price = 1, stock = 1 });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Seeded_products_are_listed_and_pages_render()
    {
        var page = await _client.GetFromJsonAsync<PagedResult<ProductDto>>("/api/products?q=키보드");
        Assert.Contains(page!.Items, p => p.Name == "무선 키보드");

        var html = await _client.GetAsync("/Products");
        Assert.Equal(HttpStatusCode.OK, html.StatusCode);
        Assert.Contains("무선 키보드", await html.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/Products/Create")).StatusCode);
    }
}
