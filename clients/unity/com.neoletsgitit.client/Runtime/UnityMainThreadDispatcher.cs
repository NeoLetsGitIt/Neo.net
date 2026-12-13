// 엔진 검증: Unity 6 (6000.0.64f1) Standalone · WebGL 빌드에서 실제 서버로 확인했다.
using System;
using System.Collections.Concurrent;
using UnityEngine;

namespace Neo.Client.Unity
{
    /// <summary>
    /// 백그라운드 스레드(HTTP 응답·SignalR 수신)에서 온 콜백을 Unity 메인 스레드의 Update 에서 실행한다.
    /// 씬이 바뀌어도 남도록 DontDestroyOnLoad 오브젝트에 붙는다. 처음 쓰기 전에 메인 스레드에서 <see cref="Instance"/> 를 한 번 불러 만든다.
    /// </summary>
    /// <example>
    /// var neo = new NeoClient(new NeoClientOptions
    /// {
    ///     BaseUrl = new Uri("https://api.example.com/"),
    ///     Dispatcher = UnityMainThreadDispatcher.Instance,
    ///     TokenStore = new PlayerPrefsTokenStore(),
    /// });
    /// </example>
    public sealed class UnityMainThreadDispatcher : MonoBehaviour, IMainThreadDispatcher
    {
        private static UnityMainThreadDispatcher _instance;
        private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();

        /// <summary>한 프레임에 실행할 최대 개수 (메시지가 몰려도 프레임이 멈추지 않게).</summary>
        public int MaxPerFrame { get; set; } = 256;

        public static UnityMainThreadDispatcher Instance
        {
            get
            {
                if (_instance != null) return _instance;
                var go = new GameObject("[Neo.Client] MainThreadDispatcher");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<UnityMainThreadDispatcher>();
                return _instance;
            }
        }

        public void Post(Action action)
        {
            if (action != null) _queue.Enqueue(action);
        }

        private void Update()
        {
            for (var i = 0; i < MaxPerFrame && _queue.TryDequeue(out var action); i++)
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }
    }
}
