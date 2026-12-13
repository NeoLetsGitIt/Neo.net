using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Neo.Identity.Contracts;
using Neo.Identity.TestHost;

namespace Neo.Identity.Tests;

/// <summary>
/// 허브 인증 (Neo.Realtime MapNeoHub): 미인증 협상 401, Bearer 헤더 또는 허브 경로의 ?access_token= 으로 JWT 인증.
/// 쿼리 토큰은 허브 경로에서만 받는다 — 일반 API 는 무시한다. 연결·push·중복 접속은 Neo.Client.Tests 가 클라이언트 SDK 로 확인한다.
/// </summary>
public class RealtimeAuthTests : IClassFixture<RefreshTokenFactory>
{
    private readonly RefreshTokenFactory _factory;

    public RealtimeAuthTests(RefreshTokenFactory factory) => _factory = factory;

    private async Task<string> AccessTokenAsync(HttpClient client)
    {
        var email = $"hub-{Guid.NewGuid():N}@neo.test";
        await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = "Passw0rd!" });
        var token = await (await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = "Passw0rd!" })).Content.ReadFromJsonAsync<TokenResponse>();
        return token!.AccessToken;
    }

    private static string Negotiate(string? accessToken = null)
        => $"{TestHostRoutes.GameHub}/negotiate?negotiateVersion=1" + (accessToken is null ? string.Empty : "&access_token=" + Uri.EscapeDataString(accessToken));

    [Fact]
    public async Task Hub_negotiate_requires_authentication()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(Negotiate(), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(Negotiate("not-a-jwt"), null)).StatusCode);
    }

    [Fact]
    public async Task Hub_accepts_jwt_in_header_or_query_but_api_ignores_query_token()
    {
        var client = _factory.CreateClient();
        var token = await AccessTokenAsync(client);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Negotiate(token), null)).StatusCode);

        using var withHeader = new HttpRequestMessage(HttpMethod.Post, Negotiate());
        withHeader.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(withHeader)).StatusCode);

        // 허브가 아닌 API 는 쿼리 토큰을 받지 않는다 (토큰이 주소·로그에 남는 일을 허브로만 좁힌다)
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{TestHostRoutes.SecureApi}?access_token={Uri.EscapeDataString(token)}")).StatusCode);
    }
}
