// 엔진 검증: Godot 4.7.2 .NET (Windows, 헤드리스) 에서 실제 서버로 확인했다.
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Neo.Client.Godot;

/// <summary>
/// 게스트 로그인의 기기 자격 증명(기기 ID · 비밀값)을 user:// 아래 JSON 파일로 저장한다. 토큰 파일과 따로 — 로그아웃해도 남는다.
/// <para>
/// 보안 한계: 파일은 암호화되지 않는다. 비밀값을 읽으면 그 게스트 계정에 들어올 수 있으므로 출시 빌드에서는 OS 보안 저장소를 권한다.
/// 게임 데이터 폴더를 지우면 게스트 계정을 잃는다.
/// </para>
/// </summary>
public sealed class FileDeviceCredentialStore : IDeviceCredentialStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileDeviceCredentialStore(string path = "user://neo_device.json")
        => _path = path.StartsWith("user://", System.StringComparison.Ordinal) || path.StartsWith("res://", System.StringComparison.Ordinal)
            ? ProjectSettings.GlobalizePath(path)
            : path;

    public async Task<DeviceCredential?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return File.Exists(_path) ? DeviceCredential.FromJson(await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false)) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            await File.WriteAllTextAsync(temp, credential.ToJson(), cancellationToken).ConfigureAwait(false);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
        finally
        {
            _gate.Release();
        }
    }
}
