// 엔진 검증: Unity 6 (6000.0.64f1) Standalone · WebGL 빌드에서 실제 서버로 확인했다.
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Neo.Client.Unity
{
    /// <summary>
    /// 메인 스레드에서만 부를 수 있는 Unity API(PlayerPrefs 등)를 Task 로 감싼다.
    /// <para>
    /// 이미 메인 스레드면 그 자리에서 실행해 끝난 Task 를 돌려준다. WebGL 은 언제나 메인 스레드이고 스레드 풀이 없어서,
    /// Dispatcher 로 넘긴 뒤 RunContinuationsAsynchronously 로 끝내면 이어짐(NeoClient 안의 ConfigureAwait(false))이 스레드 풀로 가 실행되지 않는다.
    /// 다른 스레드(데스크톱 · 모바일의 HTTP 응답 뒤)에서는 전처럼 Dispatcher 로 넘긴다.
    /// </para>
    /// </summary>
    internal static class UnityMainThread
    {
        private static int _threadId = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Capture() => _threadId = Thread.CurrentThread.ManagedThreadId;

        public static bool IsCurrent => _threadId == Thread.CurrentThread.ManagedThreadId;

        public static Task<T> Run<T>(IMainThreadDispatcher dispatcher, Func<T> work)
        {
            if (IsCurrent)
            {
                try
                {
                    return Task.FromResult(work());
                }
                catch (Exception ex)
                {
                    return Task.FromException<T>(ex);
                }
            }

            var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatcher.Post(() =>
            {
                try
                {
                    source.SetResult(work());
                }
                catch (Exception ex)
                {
                    source.SetException(ex);
                }
            });
            return source.Task;
        }
    }
}
