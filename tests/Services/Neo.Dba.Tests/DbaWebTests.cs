using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Neo.Dba.Tests;

/// <summary>들어오는 문: 로그인 전에는 화면도 회로(_blazor)도 열리지 않는다.</summary>
public sealed class DbaWebTests
{
    private static HttpClient Client(string password = "secret")
    {
        var client = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Neo:SharedPassword:Password", password);
        }).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        return client;
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/diagnostics?proc=uspPerfCpu")]
    [InlineData("/maintenance")]
    [InlineData("/servers/local")]
    public async Task Pages_send_anonymous_users_to_login(string path)
    {
        var response = await Client().GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?returnUrl=" + Uri.EscapeDataString(path), response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Circuit_is_closed_to_anonymous_users()
        => Assert.Equal(HttpStatusCode.Unauthorized, (await Client().PostAsync("/_blazor/negotiate?negotiateVersion=1", null)).StatusCode);

    [Fact]
    public async Task Password_opens_the_pages()
    {
        var client = Client();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/login", new { password = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/login", new { password = "secret" })).StatusCode);
        Assert.Contains("등록된 서버가 없습니다", await client.GetStringAsync("/"));

        Assert.Equal("/login", (await client.PostAsync("/logout", null)).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Without_a_configured_password_nobody_gets_in()
    {
        var client = Client("");
        Assert.Contains("비밀번호가 설정되지 않아", await client.GetStringAsync("/login"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/login", new { password = "" })).StatusCode);
    }

    [Theory]
    [InlineData("/maintenance", "/maintenance")]
    [InlineData("https://evil.example", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    public async Task Login_returns_only_to_this_site(string returnUrl, string expected)
        => Assert.Contains($"data-return=\"{expected}\"", await Client().GetStringAsync("/login?returnUrl=" + Uri.EscapeDataString(returnUrl)));
}
