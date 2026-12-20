using Neo.Identity.Contracts;
using Neo.Identity.TestHost;

namespace Neo.Client.Tests;

/// <summary>SDK 의 게스트 로그인 · 승격, ID 토큰 로그인 · 연결 (실제 서버 + 가짜 Apple · Google).</summary>
public class AppLoginClientTests : IClassFixture<ClientHostFactory>
{
    private const string Password = "Passw0rd!";
    private readonly ClientHostFactory _factory;

    public AppLoginClientTests(ClientHostFactory factory) => _factory = factory;

    [Fact]
    public async Task Guest_login_reuses_the_saved_device_credential_across_app_restarts()
    {
        var devices = new MemoryDeviceCredentialStore();
        var (first, _) = _factory.NewClient(devices: devices);
        var signedIn = await first.Auth.LoginAsGuestAsync();
        Assert.True(signedIn.IsSuccess, signedIn.Error?.Message);
        Assert.True(signedIn.Value.User.IsGuest);
        var credential = await devices.LoadAsync();
        Assert.NotNull(credential);
        Assert.True(credential!.DeviceSecret.Length >= 32);

        // 로그아웃해도 기기 자격 증명은 남고, 다시 켜면 같은 게스트
        await first.Auth.LogoutAsync();
        Assert.NotNull(await devices.LoadAsync());
        var (second, _) = _factory.NewClient(devices: devices);
        var again = await second.Auth.LoginAsGuestAsync();
        Assert.Equal(signedIn.Value.User.Id, again.Value.User.Id);

        var me = await second.Auth.MeAsync();
        Assert.True(me.Value.IsGuest);

        // JSON 왕복 (엔진 어댑터 저장소가 쓰는 형식)
        var restored = DeviceCredential.FromJson(credential.ToJson());
        Assert.Equal(credential.DeviceId, restored!.DeviceId);
        Assert.Null(DeviceCredential.FromJson("{broken"));
    }

    [Fact]
    public async Task Guest_display_name_is_set_on_sign_up_and_can_be_changed()
    {
        var devices = new MemoryDeviceCredentialStore();
        var (client, _) = _factory.NewClient(devices: devices);
        var signedIn = await client.Auth.LoginAsGuestAsync("새싹");
        Assert.True(signedIn.IsSuccess, signedIn.Error?.Message);
        Assert.Equal("새싹", signedIn.Value.User.DisplayName);

        var bad = await client.Auth.ChangeDisplayNameAsync("x");
        Assert.Equal(400, bad.Error!.Status);
        Assert.True(bad.Error.FieldErrors.ContainsKey("DisplayName"));

        var changed = await client.Auth.ChangeDisplayNameAsync("용사 1");
        Assert.True(changed.IsSuccess, changed.Error?.Message);
        Assert.Equal("용사 1", client.Auth.User!.DisplayName);   // 저장된 사용자 정보도
        Assert.Equal("용사 1", (await client.Auth.MeAsync()).Value.DisplayName);

        // 다른 설치(같은 기기 자격)로 다시 들어와도 이름은 처음 것이 아니라 바꾼 것 — 가입 때만 쓰인다
        var (again, _) = _factory.NewClient(devices: devices);
        var relogin = await again.Auth.LoginAsGuestAsync("다른이름");
        Assert.Equal("용사 1", relogin.Value.User.DisplayName);
    }

    [Fact]
    public async Task Upgrade_keeps_the_user_and_clears_the_device_credential()
    {
        var devices = new MemoryDeviceCredentialStore();
        var (client, _) = _factory.NewClient(devices: devices);
        var guest = await client.Auth.LoginAsGuestAsync();
        var email = $"sdk-upgrade-{Guid.NewGuid():N}@neo.test";

        var upgraded = await client.Auth.UpgradeGuestAsync(email, Password, "용사");
        Assert.True(upgraded.IsSuccess, upgraded.Error?.Message);
        Assert.Equal(guest.Value.User.Id, upgraded.Value.User.Id);
        Assert.False(client.Auth.User!.IsGuest);
        Assert.Null(await devices.LoadAsync());
        Assert.True((await client.Auth.MeAsync()).IsSuccess);   // 새 토큰으로 바뀌었다

        // 같은 기기 자격 증명을 보관해 둔 다른 설치: 승격된 기기라 409 이고 자격 증명을 지운다
        var stale = new MemoryDeviceCredentialStore();
        var (other, _) = _factory.NewClient(devices: stale);
        var credential = await LoginGuestAndGetCredentialAsync();
        await stale.SaveAsync(credential.Credential);
        var (owner, _) = _factory.NewClient(devices: stale);
        Assert.True((await owner.Auth.LoginAsGuestAsync()).IsSuccess);
        Assert.True((await owner.Auth.UpgradeGuestAsync($"sdk-stale-{Guid.NewGuid():N}@neo.test", Password)).IsSuccess);
        await stale.SaveAsync(credential.Credential);
        var conflict = await other.Auth.LoginAsGuestAsync();
        Assert.Equal(ApiErrorCodes.GuestUpgraded, conflict.Error!.Code);
        Assert.Null(await stale.LoadAsync());
    }

    private async Task<(DeviceCredential Credential, string UserId)> LoginGuestAndGetCredentialAsync()
    {
        var devices = new MemoryDeviceCredentialStore();
        var (client, _) = _factory.NewClient(devices: devices);
        var result = await client.Auth.LoginAsGuestAsync();
        return ((await devices.LoadAsync())!, result.Value.User.Id);
    }

    [Fact]
    public async Task Id_token_login_and_link_from_a_guest()
    {
        var subject = Guid.NewGuid().ToString("N");
        var email = $"sdk-google-{subject}@neo.test";
        var (client, _) = _factory.NewClient();
        var login = await client.Auth.LoginWithIdTokenAsync(ExternalTokenProviders.Google, _factory.IdTokens.CreateToken(ExternalTokenProviders.Google, subject, email, nonce: "n-1"), nonce: "n-1");
        Assert.True(login.IsSuccess, login.Error?.Message);
        Assert.Equal(email, client.Auth.User!.Email);

        var bad = await client.Auth.LoginWithIdTokenAsync(ExternalTokenProviders.Google, _factory.IdTokens.CreateToken(ExternalTokenProviders.Google, subject, email, audience: "someone-else"));
        Assert.Equal(ApiErrorCodes.ExternalTokenInvalid, bad.Error!.Code);
        Assert.True(bad.Error.IsUnauthorized);

        // 게스트 → Apple 연결 = 승격
        var devices = new MemoryDeviceCredentialStore();
        var (game, _) = _factory.NewClient(devices: devices);
        var guest = await game.Auth.LoginAsGuestAsync();
        var appleSubject = Guid.NewGuid().ToString("N");
        var linked = await game.Auth.LinkIdTokenAsync(ExternalTokenProviders.Apple, _factory.IdTokens.CreateToken(ExternalTokenProviders.Apple, appleSubject, $"sdk-apple-{appleSubject}@privaterelay.appleid.com"));
        Assert.True(linked.IsSuccess, linked.Error?.Message);
        Assert.Equal(guest.Value.User.Id, linked.Value.User.Id);
        Assert.False(linked.Value.User.IsGuest);
        Assert.Null(await devices.LoadAsync());

        var (fresh, _) = _factory.NewClient();
        Assert.Equal(ApiErrorCodes.NotSignedIn, (await fresh.Auth.LinkIdTokenAsync(ExternalTokenProviders.Apple, "x")).Error!.Code);
        Assert.Equal(ApiErrorCodes.NotSignedIn, (await fresh.Auth.UpgradeGuestAsync("a@b.c", Password)).Error!.Code);
    }
}
