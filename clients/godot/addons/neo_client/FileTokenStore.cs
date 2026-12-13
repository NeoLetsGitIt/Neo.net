// 엔진 검증: Godot 4.7.2 .NET (Windows, 헤드리스) 에서 실제 서버로 확인했다.
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Neo.Client.Godot;

/// <summary>
/// 토큰을 user:// 아래 JSON 파일로 저장한다 (앱을 다시 켜도 로그인 유지).
/// 경로는 생성할 때(메인 스레드) 실제 경로로 바꿔 두고, 읽기·쓰기는 System.IO 로 해서 어느 스레드에서 불러도 된다.
/// <para>
/// 보안 한계: 파일은 암호화되지 않는다 (Windows %APPDATA%\Godot\app_userdata\…, Android 앱 전용 저장소 등).
/// 루팅 기기나 PC 에서는 리프레시 토큰을 읽어 갈 수 있다 — 출시 빌드에서는 OS 보안 저장소를 쓰는 ITokenStore 를 권한다.
/// </para>
/// </summary>
public sealed class FileTokenStore : ITokenStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileTokenStore(string path = "user://neo_tokens.json")
        => _path = path.StartsWith("user://", System.StringComparison.Ordinal) || path.StartsWith("res://", System.StringComparison.Ordinal)
            ? ProjectSettings.GlobalizePath(path)
            : path;

    public async Task<StoredTokens?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return File.Exists(_path) ? StoredTokens.FromJson(await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false)) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";   // 쓰다 끊겨도 이전 파일이 남도록 임시 파일에 쓰고 바꾼다
            await File.WriteAllTextAsync(temp, tokens.ToJson(), cancellationToken).ConfigureAwait(false);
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
