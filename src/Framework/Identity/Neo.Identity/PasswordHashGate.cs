namespace Neo.Identity;

/// <summary>
/// 비밀번호 · 기기 비밀값의 해시 계산을 동시에 몇 개까지 할지 정한다 (Neo:Identity:MaxConcurrentPasswordHashes).
/// 해시 한 번이 CPU 를 0.1초쯤 쓰므로, 로그인이 몰리면 모든 코어가 해시에 묶여 DB 응답을 받은 요청이 이어지지 못하고
/// 연결을 쥔 채 밀린다 (연결 풀이 바닥난다). 여기서 기다리는 요청은 스레드도 DB 연결도 쥐지 않는다.
/// </summary>
public sealed class PasswordHashGate(int maxConcurrent) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(maxConcurrent, maxConcurrent);

    /// <summary>설정이 0 이면 코어의 4분의 1 (적어도 1).</summary>
    public static PasswordHashGate From(NeoIdentityOptions options)
        => new(options.MaxConcurrentPasswordHashes > 0 ? options.MaxConcurrentPasswordHashes : Math.Max(1, Environment.ProcessorCount / 4));

    public async Task<T> RunAsync<T>(Func<T> hash, CancellationToken cancellationToken = default)
    {
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return hash();
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>해시가 Identity 호출 안에 있을 때 (비밀번호 로그인 · 가입). 안에서 이 문을 다시 지나면 안 된다.</summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            _slots.Release();
        }
    }

    public void Dispose() => _slots.Dispose();
}
