namespace Neo.Framework.Tests;

/// <summary>
/// 할당 0 검사용 측정. <see cref="GC.GetAllocatedBytesForCurrentThread"/> 는 "지금까지 받은 할당 버퍼 크기 − 버퍼의 남은 칸" 이라,
/// 측정 중에 GC 등으로 런타임이 이 스레드의 할당 버퍼를 거둬 가면 그 남은 칸(최대 약 8KB)이 할당한 것처럼 늘어난다.
/// 테스트 스레드는 준비 과정에서 할당을 해 버퍼가 반쯤 차 있으므로, 다른 테스트가 병렬로 GC 를 일으키면 가끔 수천 바이트가 잡혔다
/// (할당이 전혀 없는 계산 루프도 같은 조건에서 300번 중 33번 8,176바이트로 측정됨).
/// 한 번도 할당하지 않은 새 스레드에서 재면 거둬 갈 남은 칸이 없어 측정 대상의 할당만 정확히 잡힌다.
/// </summary>
internal static class Allocations
{
    /// <summary><paramref name="action"/> 을 새 스레드에서 실행하고 그 동안 그 스레드가 할당한 바이트 수를 돌려준다.</summary>
    public static long OnFreshThread(Action action)
    {
        long allocated = 0;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                action();
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }

        return allocated;
    }
}
