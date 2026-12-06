using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Neo.Core.Paging;
using Neo.Identity.Contracts;
using Neo.Starter.Contracts;

namespace Neo.Starter.Tests;

/// <summary>테스트 클래스마다 독립된 SQLite 메모리 DB 를 쓴다 (병렬 실행 시 충돌 방지).</summary>
public sealed class StarterFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder.UseSetting("Neo:Database:DatabaseName", "starter-test-" + Guid.NewGuid().ToString("N"));
}

/// <summary>REST API + 회원(JWT·쿠키)을 실제 파이프라인으로 검증한다.</summary>
public class ItemsApiTests : IClassFixture<StarterFactory>
{
    private const string Password = "Passw0rd!";
    private readonly StarterFactory _factory;

    public ItemsApiTests(StarterFactory factory)
    {
        _factory = factory;
    }

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@neo.test";

    [Fact]
    public async Task Anyone_can_list_but_writing_requires_login()
    {
        var client = Client();
        var page = await client.GetFromJsonAsync<PagedResult<ItemDto>>("/" + ItemRoutes.Items);
        Assert.NotEmpty(page!.Items);   // 시드 데이터

        var write = await client.PostAsJsonAsync("/" + ItemRoutes.Items, new SaveItemRequest { Name = "x" });
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
    }

    [Fact]
    public async Task Jwt_user_can_manage_items_with_validation_and_duplicates()
    {
        var client = Client();
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password })).StatusCode);
        var token = await (await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password }))
            .Content.ReadFromJsonAsync<TokenResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);

        var name = "Item-" + Guid.NewGuid().ToString("N")[..6];
        var created = await client.PostAsJsonAsync("/" + ItemRoutes.Items, new SaveItemRequest { Name = name, Description = "d" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<ItemDto>())!;
        Assert.Equal(token.User.Id, item.CreatedBy);   // 감사 필드

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/" + ItemRoutes.Items, new SaveItemRequest { Name = name })).StatusCode);

        var invalid = await client.PostAsJsonAsync("/" + ItemRoutes.Items, new SaveItemRequest { Name = "" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("Name", await invalid.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/" + ItemRoutes.Item(item.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/" + ItemRoutes.Item(item.Id))).StatusCode);
    }

    [Fact]
    public async Task Json_cookie_login_works_for_same_origin_web_clients()
    {
        var browser = Client();
        var email = NewEmail();
        await browser.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password });

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync("/" + AccountRoutes.Login, new LoginRequest { Email = email, Password = Password })).StatusCode);
        Assert.Equal(email, (await browser.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!.Email);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/" + AccountRoutes.SignOut, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/" + AccountRoutes.Me)).StatusCode);
    }
}
