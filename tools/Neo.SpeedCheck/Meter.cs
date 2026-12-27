using System.Diagnostics;

namespace Neo.SpeedCheck;

/// <summary>걸린 시간을 모아 초당 처리량과 p50 · p99 로 줄인다. 여러 스레드에서 적는다.</summary>
internal sealed class Meter
{
    private readonly List<double> _milliseconds = [];
    private int _errors;

    public void Add(long startedAt)
    {
        var elapsed = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        lock (_milliseconds) _milliseconds.Add(elapsed);
    }

    public void Error() => Interlocked.Increment(ref _errors);

    public Result Finish(string name, TimeSpan duration)
    {
        lock (_milliseconds)
        {
            _milliseconds.Sort();
            double At(double p) => _milliseconds.Count == 0 ? double.NaN : _milliseconds[(int)Math.Min(_milliseconds.Count - 1, _milliseconds.Count * p)];
            return new Result(name, _milliseconds.Count / duration.TotalSeconds, At(0.5), At(0.99), _errors);
        }
    }
}

internal sealed record Result(string Name, double PerSecond, double P50, double P99, int Errors);
