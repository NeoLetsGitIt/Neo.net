using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Neo.Core.Paging;
using Neo.Heroes.Contracts;
using Neo.Identity.Contracts;

namespace Neo.Heroes.Tests;

/// <summary>Blazor 화면 + 회원(쿠키/JWT) + REST API 를 실제 파이프라인으로 검증한다.</summary>
public class HeroesWebTests : IClassFixture<HeroesFactory>
{
    private const string Password = "Passw0rd!";
    private readonly HeroesFactory _factory;

    public HeroesWebTests(HeroesFactory factory)
    {
        _factory = factory;
    }

    private HttpClient Client(bool followRedirects = true)
        => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = followRedirects, HandleCookies = true });

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@neo.test";

    private async Task<TokenResponse> RegisterAndGetTokenAsync(HttpClient client, string email)
    {
        var registered = await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password, DisplayName = "테스터" });
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        var token = await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password });
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        return (await token.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    [Fact]
    public async Task Hero_list_page_is_prerendered_with_seed_data()
    {
        var html = await Client().GetStringAsync("/heroes");
        Assert.Contains("Spider-Man", html);
        Assert.Contains("Batman", html);
    }

    [Fact]
    public async Task Protected_page_redirects_anonymous_user_to_login()
    {
        var response = await Client(followRedirects: false).GetAsync("/heroes/new");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/account/login", response.Headers.Location!.PathAndQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Api_write_requires_authentication()
    {
        var response = await Client().PostAsJsonAsync("/" + HeroRoutes.Heroes, new SaveHeroRequest { HeroName = "X", ComicId = 1 });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Jwt_user_can_manage_heroes_and_is_audited()
    {
        var client = Client();
        var email = NewEmail();
        var token = await RegisterAndGetTokenAsync(client, email);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var me = await client.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me);
        Assert.Equal(email, me!.Email);

        var name = "Hero-" + Guid.NewGuid().ToString("N")[..6];
        var created = await client.PostAsJsonAsync("/" + HeroRoutes.Heroes, new SaveHeroRequest { HeroName = name, FirstName = "길동", LastName = "홍", ComicId = 2 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var hero = (await created.Content.ReadFromJsonAsync<HeroDto>())!;

        Assert.Equal("DC", hero.ComicName);
        Assert.Equal(token.User.Id, hero.CreatedBy);   // 감사 필드에 JWT 사용자 기록

        var duplicate = await client.PostAsJsonAsync("/" + HeroRoutes.Heroes, new SaveHeroRequest { HeroName = name, ComicId = 1 });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var invalid = await client.PostAsJsonAsync("/" + HeroRoutes.Heroes, new SaveHeroRequest { HeroName = "", ComicId = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("ComicId", await invalid.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/" + HeroRoutes.Hero(hero.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/" + HeroRoutes.Hero(hero.Id))).StatusCode);
    }

    [Fact]
    public async Task Public_api_lists_and_searches()
    {
        var page = await Client().GetFromJsonAsync<PagedResult<HeroDto>>("/" + HeroRoutes.Heroes + "?q=man");
        Assert.Contains(page!.Items, h => h.HeroName == "Spider-Man");
        Assert.All(page.Items, h => Assert.Contains("man", h.HeroName + h.FirstName + h.LastName, StringComparison.OrdinalIgnoreCase));

        var comics = await Client().GetFromJsonAsync<List<ComicDto>>("/" + HeroRoutes.Comics);
        Assert.Equal(new[] { "DC", "Marvel" }, comics!.Select(c => c.Name));
    }

    [Fact]
    public async Task Hero_pages_follow_culture_cookie()
    {
        var client = Client(followRedirects: false);
        await client.GetAsync("/culture/en?returnUrl=%2Fheroes");
        var page = await client.GetStringAsync("/heroes");
        Assert.Contains("Add hero", page);
        Assert.Contains("Spider-Man", page);

        Assert.Contains("히어로 등록", await Client().GetStringAsync("/heroes")); // 쿠키 없으면 기본(ko)
    }
}
