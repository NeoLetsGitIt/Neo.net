using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Neo.Identity.Contracts;

namespace Neo.Starter.Tests;

/// <summary>회원(쿠키 로그인)을 실제 파이프라인으로 검증한다.</summary>
public class AccountApiTests : IClassFixture<StarterFactory>
{
    private const string Password = "Passw0rd!";
    private readonly StarterFactory _factory;

    public AccountApiTests(StarterFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Json_cookie_login_works_for_same_origin_web_clients()
    {
        var browser = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var email = $"user-{Guid.NewGuid():N}@neo.test";
        await browser.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password });

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync("/" + AccountRoutes.Login, new LoginRequest { Email = email, Password = Password })).StatusCode);
        Assert.Equal(email, (await browser.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!.Email);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/" + AccountRoutes.SignOut, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/" + AccountRoutes.Me)).StatusCode);
    }
}
