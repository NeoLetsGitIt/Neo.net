using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Neo.Sample.Web.Tests;

/// <summary>화면과 API 오류 메시지가 요청 언어(Accept-Language, ?culture=)를 따르는지 검사한다.</summary>
public class LocalizationTests : IClassFixture<SampleFactory>
{
    private readonly SampleFactory _factory;

    public LocalizationTests(SampleFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("ko", "상품 등록", "상품이 이미 있습니다")]
    [InlineData("en", "New product", "already exists")]
    public async Task Pages_and_errors_follow_request_language(string culture, string pageText, string conflictText)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(culture);

        var html = await (await client.GetAsync("/Products")).Content.ReadAsStringAsync();
        Assert.Contains(pageText, html);
        Assert.Contains($"<html lang=\"{culture}\">", html);

        var name = "loc-" + Guid.NewGuid().ToString("N")[..8];
        await client.PostAsJsonAsync("/api/products", new { name, price = 1, stock = 1 });
        var conflict = await client.PostAsJsonAsync("/api/products", new { name, price = 1, stock = 1 });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var problem = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
        Assert.Contains(conflictText, problem.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Query_string_overrides_browser_language()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ko");

        var html = await (await client.GetAsync("/?culture=en")).Content.ReadAsStringAsync();

        Assert.Contains("Neo.net sample service", html);
    }
}
