using System.Security.Cryptography;
using System.Text.Json;

namespace Neo.Client;

/// <summary>
/// 게스트(기기) 로그인 자격 증명: 앱 설치마다 한 번 만드는 기기 ID 와 기기 비밀값.
/// 로그아웃해도 지우지 않는다 — 지우면 그 게스트 계정에 다시 들어올 수 없다 (승격하면 SDK 가 지운다).
/// </summary>
public sealed class DeviceCredential
{
    public string DeviceId { get; set; } = string.Empty;

    public string DeviceSecret { get; set; } = string.Empty;

    /// <summary>새 기기 ID (Guid 32자) · 비밀값(32바이트 난수 → Base64Url 43자).</summary>
    public static DeviceCredential Create()
    {
        var bytes = new byte[32];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
        var secret = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new DeviceCredential { DeviceId = Guid.NewGuid().ToString("N"), DeviceSecret = secret };
    }

    public string ToJson() => JsonSerializer.Serialize(this, NeoClientJsonContext.Default.DeviceCredential);

    public static DeviceCredential? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var credential = JsonSerializer.Deserialize(json!, NeoClientJsonContext.Default.DeviceCredential);
            return credential is null || string.IsNullOrEmpty(credential.DeviceId) || string.IsNullOrEmpty(credential.DeviceSecret) ? null : credential;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// 기기 자격 증명 저장소 (기본 메모리 — 앱을 끄면 게스트 계정을 잃는다).
/// 엔진 어댑터: Unity PlayerPrefsDeviceCredentialStore, Godot FileDeviceCredentialStore. 비밀값은 비밀번호와 같으므로 가능하면 OS 보안 저장소를 쓴다.
/// </summary>
public interface IDeviceCredentialStore
{
    Task<DeviceCredential?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

public sealed class MemoryDeviceCredentialStore : IDeviceCredentialStore
{
    private DeviceCredential? _credential;

    public Task<DeviceCredential?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_credential);

    public Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken = default)
    {
        _credential = credential;
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        _credential = null;
        return Task.CompletedTask;
    }
}
