using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Neo.Identity.Contracts;

namespace Neo.Identity.Tests;

/// <summary>게스트 로그인 + 표시 이름 규칙(고유 · 바꾸기 간격 · 필터)을 켠 TestHost.</summary>
public sealed class DisplayNameFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Neo:Database:DatabaseName", "neo-displayname-" + Guid.NewGuid().ToString("N"));
        builder.UseSetting("Neo:Identity:Guest:Enabled", "true");
        builder.UseSetting("Neo:Identity:DisplayName:RequireUnique", "true");
        builder.UseSetting("Neo:Identity:DisplayName:MaxLength", "12");
        builder.ConfigureTestServices(services => services.AddSingleton<IDisplayNameFilter, BlockAdminFilter>());
    }

    private sealed class BlockAdminFilter : IDisplayNameFilter
    {
        public ValueTask<string?> CheckAsync(string displayName, string? userId, CancellationToken cancellationToken)
            => ValueTask.FromResult(displayName.Contains("admin", StringComparison.OrdinalIgnoreCase) ? "account.display_name_blocked" : null);
    }
}

/// <summary>게스트 표시 이름 · 표시 이름 바꾸기 (규칙 · 필터 · 고유성).</summary>
public class DisplayNameTests : IClassFixture<DisplayNameFactory>
{
    private readonly DisplayNameFactory _factory;

    public DisplayNameTests(DisplayNameFactory factory) => _factory = factory;

    private static GuestLoginRequest NewDevice(string? displayName = null) => new()
    {
        DeviceId = Guid.NewGuid().ToString("N"),
        DeviceSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        DisplayName = displayName,
    };

    private async Task<(HttpResponseMessage Response, TokenResponse? Token)> GuestAsync(GuestLoginRequest request)
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/" + AccountRoutes.Guest, request);
        return (response, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TokenResponse>() : null);
    }

    private HttpClient Authorized(TokenResponse token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return client;
    }

    private static async Task<string> FieldErrorAsync(HttpResponseMessage response, string field)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
        using var json = JsonDocument.Parse(text);
        return json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString()!;
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString()!;
    }

    private static string Unique(string prefix) => prefix + RandomNumberGenerator.GetInt32(100_000, 999_999);

    [Fact]
    public async Task Guest_gets_the_display_name_only_on_first_sign_up()
    {
        var name = Unique("새싹");
        var device = NewDevice("  " + name + " ");
        var (first, token) = await GuestAsync(device);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(name, token!.User!.DisplayName);   // 앞뒤 공백을 잘라 낸다

        device.DisplayName = Unique("다른이름");
        var (_, again) = await GuestAsync(device);
        Assert.Equal(name, again!.User!.DisplayName);   // 이미 있는 게스트면 무시

        var (_, nameless) = await GuestAsync(NewDevice());
        Assert.Null(nameless!.User!.DisplayName);
    }

    [Theory]
    [InlineData("a", "DisplayName")]                  // 너무 짧다
    [InlineData("아주아주아주아주긴이름입니다", "DisplayName")]   // 12자 넘음
    [InlineData("두  칸", "DisplayName")]              // 연속 공백
    [InlineData("탭\t이름", "DisplayName")]
    [InlineData("<script>", "DisplayName")]
    public async Task Invalid_guest_display_names_are_rejected_without_creating_the_account(string name, string field)
    {
        var device = NewDevice(name);
        var (response, _) = await GuestAsync(device);
        Assert.False(string.IsNullOrEmpty(await FieldErrorAsync(response, field)));

        device.DisplayName = null;   // 같은 기기로 다시 — 앞의 요청이 계정을 만들지 않았다
        var (retry, token) = await GuestAsync(device);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Null(token!.User!.DisplayName);
    }

    [Fact]
    public async Task Display_name_change_applies_rules_filter_and_uniqueness()
    {
        var (_, a) = await GuestAsync(NewDevice(Unique("가")));
        var (_, b) = await GuestAsync(NewDevice());
        var client = Authorized(b!);

        var taken = await client.PutAsJsonAsync("/" + AccountRoutes.DisplayName, new ChangeDisplayNameRequest { DisplayName = a!.User!.DisplayName!.ToUpperInvariant() });
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("account.display_name_taken", await CodeAsync(taken));

        var blocked = await client.PutAsJsonAsync("/" + AccountRoutes.DisplayName, new ChangeDisplayNameRequest { DisplayName = "Admin" });
        Assert.False(string.IsNullOrEmpty(await FieldErrorAsync(blocked, "DisplayName")));   // 필터 사유 (account.display_name_blocked)

        var name = Unique("용사");
        var changed = await client.PutAsJsonAsync("/" + AccountRoutes.DisplayName, new ChangeDisplayNameRequest { DisplayName = name });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(name, (await changed.Content.ReadFromJsonAsync<UserDto>())!.DisplayName);

        var me = await client.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me);
        Assert.Equal(name, me!.DisplayName);

        var same = await client.PutAsJsonAsync("/" + AccountRoutes.DisplayName, new ChangeDisplayNameRequest { DisplayName = name });
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);   // 내 이름은 고유성에 걸리지 않는다

        var anonymous = await _factory.CreateClient().PutAsJsonAsync("/" + AccountRoutes.DisplayName, new ChangeDisplayNameRequest { DisplayName = Unique("x") });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }
}
