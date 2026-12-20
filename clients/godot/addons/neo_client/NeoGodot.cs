// 엔진 검증: Godot 4.7.2 .NET (Windows, 헤드리스) 에서 샘플 세 개(Clicker · Chess · Wander)의 시나리오로 확인했다.
using System;
using Godot;

namespace Neo.Client.Godot;

/// <summary>
/// Godot 메인 스레드 디스패처 — 노드를 추가하거나 Autoload 를 등록할 필요가 없다.
/// 처음 <see cref="MainThread"/> 를 읽을 때(메인 스레드 — 보통 첫 씬의 <c>_Ready</c>) <c>SceneTree.ProcessFrame</c> 에 걸어,
/// 매 프레임 백그라운드 콜백(HTTP 응답 · 실시간 수신)을 메인 스레드에서 실행한다. 일시정지 중에도 돈다.
/// 노드가 아닌 클래스라 애드온 폴더를 복사하지 않고 csproj 의 <c>&lt;Compile Include=… Link=…/&gt;</c> 로 가져와도 된다.
/// </summary>
/// <example>
/// <code>
/// var neo = new NeoClient(new NeoClientOptions { BaseUrl = server, Dispatcher = NeoGodot.MainThread, TokenStore = new FileTokenStore() });
/// </code>
/// </example>
public static class NeoGodot
{
    private static QueueDispatcher? _mainThread;
    private static SceneTree? _tree;

    /// <summary>프레임마다 비우는 큐 — <see cref="NeoClientOptions.Dispatcher"/> 에 넣는다. 콜백 예외는 <c>GD.PushError</c> 로.</summary>
    public static QueueDispatcher MainThread
    {
        get
        {
            var queue = _mainThread ??= CreateQueue();
            Install(queue);
            return queue;
        }
    }

    private static QueueDispatcher CreateQueue()
    {
        var queue = new QueueDispatcher();
        queue.UnhandledException += ex => GD.PushError($"[Neo.Client] {ex}");
        return queue;
    }

    /// <summary>
    /// 지금 SceneTree 에 건다 (이미 걸었으면 그대로). 메인 루프가 SceneTree 가 아니면(직접 만든 MainLoop) 예외 —
    /// 그때는 큐를 <c>new QueueDispatcher()</c> 로 만들어 루프에서 <see cref="QueueDispatcher.Drain"/> 을 부른다.
    /// </summary>
    private static void Install(QueueDispatcher queue)
    {
        var tree = Engine.GetMainLoop() as SceneTree
            ?? throw new InvalidOperationException("NeoGodot.MainThread 는 SceneTree 메인 루프에서만 쓸 수 있습니다 — 직접 만든 루프면 QueueDispatcher.Drain() 을 부르세요.");
        if (ReferenceEquals(tree, _tree)) return;
        _tree = tree;
        tree.ProcessFrame += () => queue.Drain();
    }
}
