using System.Collections.Concurrent;

namespace Neo.Client;

/// <summary>
/// 엔진 중립 메인 스레드 큐: 아무 스레드에서 <see cref="Post"/> 한 콜백을, 엔진의 프레임 훅이 메인 스레드에서 <see cref="Drain"/> 으로 실행한다.
/// 노드 · 컴포넌트가 아니라서 엔진 프로젝트에 파일을 복사할 필요가 없다 — Godot 은 애드온의 <c>NeoGodot.MainThread</c> 가
/// <c>SceneTree.ProcessFrame</c> 에 이것을 걸어 둔다. 다른 엔진 · 직접 만든 루프는 매 프레임 <see cref="Drain"/> 만 부른다.
/// </summary>
public sealed class QueueDispatcher : IMainThreadDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();

    /// <summary>한 번의 <see cref="Drain"/> 에 실행할 최대 개수 (나머지는 다음 프레임). 기본 1024.</summary>
    public int MaxPerDrain { get; set; } = 1024;

    /// <summary>
    /// 콜백이 던진 예외. 걸어 두면 예외를 넘기고 다음 콜백을 이어서 실행한다 (엔진 로그로 보내기 좋다).
    /// 걸지 않으면 <see cref="Drain"/> 이 그 예외를 그대로 던진다 (남은 콜백은 큐에 남아 다음 <see cref="Drain"/> 에서).
    /// </summary>
    public event Action<Exception>? UnhandledException;

    /// <summary>아직 실행하지 않은 콜백 수.</summary>
    public int Pending => _queue.Count;

    public void Post(Action action)
    {
        if (action is not null) _queue.Enqueue(action);
    }

    /// <summary>메인 스레드에서 불러 쌓인 콜백을 실행한다 (최대 <see cref="MaxPerDrain"/>). 실행한 수를 돌려준다.</summary>
    public int Drain()
    {
        var ran = 0;
        while (ran < MaxPerDrain && _queue.TryDequeue(out var action))
        {
            ran++;
            try
            {
                action();
            }
            catch (Exception ex) when (UnhandledException is { } handler)
            {
                handler(ex);
            }
        }

        return ran;
    }
}
