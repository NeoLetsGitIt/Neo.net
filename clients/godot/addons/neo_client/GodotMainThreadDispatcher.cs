// 엔진 검증: Godot 4.7.2 .NET (Windows, 헤드리스) 에서 실제 서버로 확인했다.
using System;
using System.Collections.Concurrent;
using Godot;

namespace Neo.Client.Godot;

/// <summary>
/// 백그라운드 스레드(HTTP 응답·SignalR 수신)에서 온 콜백을 Godot 메인 스레드의 _Process 에서 실행한다.
/// 프로젝트 설정 → Autoload 에 이 스크립트를 "NeoDispatcher" 로 등록하거나, 첫 씬에서 AddChild 한다.
/// 씬 트리를 만지는 코드(노드 추가·라벨 갱신)는 메인 스레드에서만 해야 하므로 NeoClientOptions.Dispatcher 에 넣는다.
/// </summary>
/// <remarks>예전 방식 — 그대로 동작한다. 새 코드는 노드 · Autoload 가 필요 없는 <see cref="NeoGodot.MainThread"/> 를 쓴다.</remarks>
[Obsolete("NeoGodot.MainThread 를 쓰세요 — 노드 · Autoload 없이 SceneTree.ProcessFrame 에서 비웁니다.")]
public partial class GodotMainThreadDispatcher : Node, IMainThreadDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();

    /// <summary>한 프레임에 실행할 최대 개수.</summary>
    public int MaxPerFrame { get; set; } = 256;

    public override void _Ready() => ProcessMode = ProcessModeEnum.Always;   // 일시정지 중에도 네트워크 콜백은 받는다

    public void Post(Action action)
    {
        if (action is not null) _queue.Enqueue(action);
    }

    public override void _Process(double delta)
    {
        for (var i = 0; i < MaxPerFrame && _queue.TryDequeue(out var action); i++)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                GD.PushError($"[Neo.Client] {ex}");
            }
        }
    }
}
