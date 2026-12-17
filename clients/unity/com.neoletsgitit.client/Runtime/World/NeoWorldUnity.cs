// 엔진 검증: Unity 6 (6000.0.64f1) WebGL 빌드에서 Neo Wander 샘플 서버로 확인했다.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Neo.Client.World;
using UnityEngine;

namespace Neo.Client.Unity
{
    /// <summary>
    /// 플랫폼에 맞는 월드 연결 설정 — WebGL 빌드는 브라우저 WebSocket 브리지(<see cref="NeoWebGLWorldTransport"/>), 그 밖은 TCP(또는 <c>preferWebSocket</c> 이면 WebSocket).
    /// </summary>
    /// <remarks>
    /// WebGL 에는 스레드 풀 · 타이머가 없어 <c>Task.Run</c> · <c>Task.Delay</c> · <c>CancelAfter</c> 가 끝나지 않는다 (Unity 6 WebGL 에서 확인).
    /// 그래서 WebGL 설정은 <see cref="WorldConnectionOptions.SingleThreaded"/> 를 켜고 기다림을 프레임으로 잰다(<see cref="FrameDelay"/>).
    /// </remarks>
    /// <example>
    /// var world = new NeoWorld(neo, NeoWorldUnity.Options());
    /// var entered = await world.EnterAsync(characterId);
    /// </example>
    public static class NeoWorldUnity
    {
        /// <summary>WebGL 빌드인지 (월드 전송이 브라우저 WebSocket 인지).</summary>
        public static bool IsWebGL
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>새 설정. 이미 만든 설정은 <see cref="Apply"/>.</summary>
        public static WorldConnectionOptions Options(bool preferWebSocket = false) => Apply(new WorldConnectionOptions { PreferWebSocket = preferWebSocket });

        /// <summary>WebGL 이면 전송을 브라우저 WebSocket 브리지로 바꾼다 (다른 플랫폼은 그대로).</summary>
        public static WorldConnectionOptions Apply(WorldConnectionOptions options)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            options.PreferWebSocket = true;
            options.TransportFactory = _ => new NeoWebGLWorldTransport();
            options.SingleThreaded = true;
            options.Delay = FrameDelay;
#endif
            return options;
        }

        /// <summary>
        /// SynchronizationContext 를 잠시 비우고 실행한다 — 메인 스레드(UnitySynchronizationContext)에서 Task 를 끝내면 <c>ConfigureAwait(false)</c> 이어짐이
        /// 그 자리에서 돌지 않고 스레드 풀로 넘어가는데, WebGL 에는 스레드 풀이 없어 끝내 실행되지 않는다. WebGL 브리지 · 타이머가 Task 를 끝낼 때 쓴다.
        /// </summary>
        public static void CompleteInline(Action complete)
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                complete();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        /// <summary>
        /// 프레임(Update)으로 재는 기다림 — 타이머가 없는 WebGL 의 <c>Task.Delay</c> 대신. 메인 스레드에서만 부른다.
        /// 시간은 <c>Time.realtimeSinceStartupAsDouble</c> (timeScale · 일시정지와 무관). 탭이 백그라운드면 브라우저가 프레임을 늦춰 함께 늦어진다.
        /// </summary>
        public static Task FrameDelay(TimeSpan delay, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled(cancellationToken);
            if (delay <= TimeSpan.Zero) return Task.CompletedTask;
            return NeoFrameTimers.Instance.Add(delay, cancellationToken);
        }
    }

    /// <summary>프레임마다 만기된 기다림을 끝낸다 (<see cref="NeoWorldUnity.FrameDelay"/>).</summary>
    internal sealed class NeoFrameTimers : MonoBehaviour
    {
        private static NeoFrameTimers? _instance;
        private readonly List<Timer> _timers = new List<Timer>();

        public static NeoFrameTimers Instance
        {
            get
            {
                if (_instance != null) return _instance;
                var go = new GameObject("[Neo.Client] FrameTimers");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<NeoFrameTimers>();
                return _instance;
            }
        }

        public Task Add(TimeSpan delay, CancellationToken cancellationToken)
        {
            var timer = new Timer(Time.realtimeSinceStartupAsDouble + delay.TotalSeconds);
            if (cancellationToken.CanBeCanceled)
                timer.Registration = cancellationToken.Register(() => NeoWorldUnity.CompleteInline(() => timer.Source.TrySetCanceled(cancellationToken)));
            _timers.Add(timer);
            return timer.Source.Task;
        }

        private void Update()
        {
            if (_timers.Count == 0) return;
            var now = Time.realtimeSinceStartupAsDouble;
            for (var i = _timers.Count - 1; i >= 0; i--)
            {
                var timer = _timers[i];
                if (!timer.Source.Task.IsCompleted && now < timer.Due) continue;
                _timers.RemoveAt(i);
                timer.Registration.Dispose();
                NeoWorldUnity.CompleteInline(() => timer.Source.TrySetResult(true));
            }
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            foreach (var timer in _timers)
            {
                timer.Registration.Dispose();
                timer.Source.TrySetCanceled();
            }

            _timers.Clear();
        }

        private sealed class Timer
        {
            public Timer(double due) => Due = due;

            public double Due { get; }

            public TaskCompletionSource<bool> Source { get; } = new TaskCompletionSource<bool>();

            public CancellationTokenRegistration Registration { get; set; }
        }
    }
}
