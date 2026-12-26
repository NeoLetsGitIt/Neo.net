using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Neo.Web;
using Neo.Web.Security;

namespace Neo.Framework.Tests;

public class SharedPasswordTests
{
    private static async Task<WebApplication> StartAsync(string password, string? keys = null, int attempts = 10)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddNeoWeb(o =>
        {
            o.EnableSwagger = false;
            o.ErrorPagePath = null;
            o.DataProtectionKeysPath = keys;
        });
        builder.AddNeoSharedPassword(o =>
        {
            o.Password = password;
            o.Attempts = attempts;
        });
        var app = builder.Build();
        app.UseNeoWeb();
        app.MapNeoSharedPassword();
        app.MapGet("/secret", () => "ok").RequireAuthorization(SharedPassword.Policy);
        await app.StartAsync();
        return app;
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string password, bool token = false)
        => client.PostAsJsonAsync("/api/login", new { password, token });

    private static async Task<string> CodeAsync(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    [Fact]
    public async Task Cookie_opens_the_policy_and_wrong_password_does_not()
    {
        await using var app = await StartAsync("right");
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/secret")).StatusCode);

        var wrong = await LoginAsync(client, "wrong");
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal("wrong_password", await CodeAsync(wrong));

        var right = await LoginAsync(client, "right");
        Assert.Equal(HttpStatusCode.NoContent, right.StatusCode);
        var cookie = Assert.Single(right.Headers.GetValues("Set-Cookie"));
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        Assert.Equal("ok", await client.GetStringAsync("/secret"));
    }

    [Fact]
    public async Task Token_works_until_the_password_changes()
    {
        var keys = Directory.CreateTempSubdirectory("neo-keys").FullName;
        try
        {
            string token;
            await using (var app = await StartAsync("first", keys))
            {
                using var client = app.GetTestClient();
                var login = await LoginAsync(client, "first", token: true);
                Assert.False(login.Headers.Contains("Set-Cookie"));
                token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
                Assert.Equal(HttpStatusCode.OK, await GetAsync(client, token));
            }

            // 다시 켜도 그대로 들어오고, 비밀번호를 바꾸면 막힌다
            await using (var same = await StartAsync("first", keys))
                Assert.Equal(HttpStatusCode.OK, await GetAsync(same.GetTestClient(), token));
            await using (var changed = await StartAsync("second", keys))
                Assert.NotEqual(HttpStatusCode.OK, await GetAsync(changed.GetTestClient(), token));
        }
        finally
        {
            Directory.Delete(keys, recursive: true);
        }
    }

    [Fact]
    public async Task Empty_password_lets_nobody_in()
    {
        await using var app = await StartAsync("");
        Assert.Equal(HttpStatusCode.Forbidden, (await LoginAsync(app.GetTestClient(), "")).StatusCode);
    }

    [Fact]
    public async Task Guessing_is_limited()
    {
        await using var app = await StartAsync("right", attempts: 2);
        using var client = app.GetTestClient();
        await LoginAsync(client, "1");
        await LoginAsync(client, "2");
        var blocked = await LoginAsync(client, "right");
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal("rate_limited", await CodeAsync(blocked));
    }

    private static async Task<HttpStatusCode> GetAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/secret");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }
}
