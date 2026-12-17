using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Neo.World.Characters;

/// <summary>
/// 지연 저장 (§7 write-behind): 존 틱 밖의 한 작업자가 대기열(크기 제한)에서 캐릭터를 꺼내 DB 에 쓴다.
/// 한 작업자가 쓰므로 같은 캐릭터의 버전이 차례로 오른다. 버전 충돌이면 로그만 남기고 그 캐릭터는 더 쓰지 않는다 (덮어쓰기 방지).
/// 퇴장 · 존 이동 · kick 저장은 따로 줄을 서서 주기 저장보다 먼저 쓴다 — 주기 저장이 밀려(플레이어가 많고 DB 가 느릴 때) 퇴장 저장이 시간을 넘기면,
/// 잠금을 넘긴 다음 서버가 옛 저장본을 읽고 그 서버의 저장이 버전 충돌로 막힌다. 닫힌 캐릭터(<see cref="WorldCharacterState.Closed"/>)의 주기 저장은 버린다 —
/// 퇴장 저장이 앞질러 쓴 뒤라 잠금이 이미 넘어갔을 수 있다.
/// </summary>
internal sealed class WorldCharacterSaver(ICharacterStore store, WorldPersistenceOptions options, ILogger<WorldCharacterSaver> logger)
{
    private readonly Channel<SaveJob> _queue = Channel.CreateBounded<SaveJob>(new BoundedChannelOptions(options.SaveQueueCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });

    private readonly Channel<SaveJob> _urgent = Channel.CreateUnbounded<SaveJob>(new UnboundedChannelOptions { SingleReader = true });
    private Task? _loop;
    private volatile bool _abandoned;

    /// <summary>쓴 횟수 (테스트 · 지표).</summary>
    public long SaveCount => Interlocked.Read(ref _saveCount);

    private long _saveCount;

    public void Start() => _loop = Task.Run(LoopAsync);

    /// <summary>대기열을 닫고 남은 것을 다 쓴다.</summary>
    public async Task StopAsync()
    {
        _urgent.Writer.TryComplete();
        _queue.Writer.TryComplete();
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }
    }

    /// <summary>프로세스가 죽은 것처럼 — 대기열의 것을 쓰지 않고 버린다 (테스트).</summary>
    public void Abandon()
    {
        _abandoned = true;
        _urgent.Writer.TryComplete();
        _queue.Writer.TryComplete();
    }

    /// <summary>주기 저장: 대기열이 가득 차면 이번엔 건너뛴다 (다음 간격에 다시).</summary>
    public bool TryEnqueue(WorldCharacterState state) => !_abandoned && _queue.Writer.TryWrite(new SaveJob(state, null));

    /// <summary>퇴장 · 존 이동 · kick 저장: 쓸 때까지 기다린다 (최대 <paramref name="timeout"/> — 넘으면 저장은 뒤에서 계속된다).</summary>
    public async Task<bool> SaveAsync(WorldCharacterState state, TimeSpan timeout)
    {
        if (_abandoned)
        {
            return false;
        }

        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            await _urgent.Writer.WriteAsync(new SaveJob(state, done), cts.Token).ConfigureAwait(false);
            return await done.Task.WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
        {
            logger.LogWarning("캐릭터 {Character} 저장을 {Timeout}초 안에 끝내지 못했습니다 (대기열에 있으면 뒤에서 계속)", state.CharacterId, timeout.TotalSeconds);
            return false;
        }
    }

    private async Task LoopAsync()
    {
        while (await NextAsync().ConfigureAwait(false) is { } job)
        {
            if (_abandoned)
            {
                job.Done?.TrySetResult(false);
                continue;
            }

            if (job.Done is null && job.State.Closed)
            {
                continue; // 주기 저장인데 이미 퇴장 저장을 했다 (앞질러 썼다)
            }

            // 주의: Done?.TrySetResult(await ...) 로 쓰면 Done 이 null 일 때(주기 저장) 쓰기 자체를 건너뛴다
            var written = await WriteAsync(job.State).ConfigureAwait(false);
            job.Done?.TrySetResult(written);
        }
    }

    /// <summary>다음 일: 퇴장 저장 먼저, 없으면 주기 저장. 둘 다 닫히고 비면 null.</summary>
    private async Task<SaveJob?> NextAsync()
    {
        while (true)
        {
            if (_urgent.Reader.TryRead(out var urgent))
            {
                return urgent;
            }

            if (_queue.Reader.TryRead(out var job))
            {
                return job;
            }

            var urgentDone = _urgent.Reader.Completion.IsCompleted;
            var queueDone = _queue.Reader.Completion.IsCompleted;
            if (urgentDone && queueDone)
            {
                return null; // 둘 다 닫혔고 비었다
            }

            // 어느 쪽이든 들어오면 (닫히면 false — 다시 돌며 Completion 을 본다)
            var waits = new List<Task<bool>>(2);
            if (!urgentDone)
            {
                waits.Add(_urgent.Reader.WaitToReadAsync().AsTask());
            }

            if (!queueDone)
            {
                waits.Add(_queue.Reader.WaitToReadAsync().AsTask());
            }

            await Task.WhenAny(waits).ConfigureAwait(false);
        }
    }

    private async Task<bool> WriteAsync(WorldCharacterState state)
    {
        if (state.Conflicted)
        {
            return false;
        }

        if (!state.IsDirty)
        {
            return true;
        }

        var (snapshot, changes) = state.Snapshot();
        try
        {
            var result = await store.SaveAsync(snapshot).ConfigureAwait(false);
            switch (result.Status)
            {
                case CharacterSaveStatus.Saved:
                    state.Saved(result.Version, changes);
                    Interlocked.Increment(ref _saveCount);
                    return true;
                case CharacterSaveStatus.Conflict:
                    state.MarkConflicted();
                    logger.LogWarning("캐릭터 {Character} 저장 충돌: 읽은 버전 {Expected}, DB 버전 {Actual} — 다른 곳이 먼저 저장했다. 덮어쓰지 않는다", state.CharacterId, snapshot.ExpectedVersion, result.Version);
                    return false;
                default:
                    state.MarkConflicted();
                    logger.LogWarning("캐릭터 {Character} 저장: DB 에 없다 (지워졌다)", state.CharacterId);
                    return false;
            }
        }
        catch (Exception ex)
        {
            // DB 장애 — 바뀐 표시는 그대로라 다음 주기 · 퇴장 때 다시 쓴다
            logger.LogError(ex, "캐릭터 {Character} 저장 실패 — 다음에 다시", state.CharacterId);
            return false;
        }
    }

    private sealed record SaveJob(WorldCharacterState State, TaskCompletionSource<bool>? Done);
}
