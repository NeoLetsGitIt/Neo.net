using System.Collections.Concurrent;

namespace Neo.World.Entry;

/// <summary>
/// 파티 · 길드마다 마지막으로 본 버전 — 늦게 온 옛 소식을 버리는 데 쓴다. 이 서버에 그 구성원이 더 없어도 잠시(<see cref="Keep"/>)는 들고 있다가 치운다
/// (바로 지우면 뒤늦게 온 옛 메시지가 새것처럼 보인다). 바꾸기는 부르는 쪽의 잠금 안에서.
/// </summary>
internal sealed class WorldVersionMap(TimeProvider time)
{
    /// <summary>구성원이 없는 묶음의 버전을 들고 있는 시간 — 서버 간 메시지가 늦을 수 있는 시간보다 넉넉히.</summary>
    internal static readonly TimeSpan Keep = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (long Version, DateTimeOffset At)> _seen = new(StringComparer.Ordinal);

    public int Count => _seen.Count;

    public bool TryGet(string id, out long version)
    {
        var found = _seen.TryGetValue(id, out var seen);
        version = seen.Version;
        return found;
    }

    public void Set(string id, long version) => _seen[id] = (version, time.GetUtcNow());

    /// <summary>오래됐고 <paramref name="inUse"/> 가 아닌 것을 지우고, 지운 ID 를 돌려준다.</summary>
    public List<string> Sweep(Func<string, bool> inUse)
    {
        var before = time.GetUtcNow() - Keep;
        var stale = _seen.Where(s => s.Value.At <= before && !inUse(s.Key)).Select(s => s.Key).ToList();
        stale.ForEach(id => _seen.TryRemove(id, out _));
        return stale;
    }
}
