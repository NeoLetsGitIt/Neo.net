namespace Neo.Infrastructure.Caching;

/// <summary>키마다 하나씩만 들어가는 프로세스 안 잠금. 쓰는 쪽이 없어진 키는 바로 지워 키 종류가 많아도 쌓이지 않는다.</summary>
internal sealed class KeyedLock
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>지금 잡고 있거나 기다리는 키의 수.</summary>
    internal int Count
    {
        get
        {
            lock (_entries) return _entries.Count;
        }
    }

    /// <summary>잠금을 얻을 때까지 기다린다. 돌려받은 값을 Dispose 하면 풀린다.</summary>
    public async ValueTask<IDisposable> AcquireAsync(string key, CancellationToken cancellationToken)
    {
        Entry? entry;
        lock (_entries)
        {
            if (!_entries.TryGetValue(key, out entry)) _entries[key] = entry = new Entry();
            entry.Users++;
        }

        try
        {
            await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Leave(key, entry);
            throw;
        }

        return new Releaser(this, key, entry);
    }

    private void Leave(string key, Entry entry)
    {
        lock (_entries)
            if (--entry.Users == 0) _entries.Remove(key);
    }

    private sealed class Entry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        /// <summary>잡고 있거나 기다리는 쪽의 수 (_entries 를 잠그고 바꾼다).</summary>
        public int Users;
    }

    private sealed class Releaser : IDisposable
    {
        private readonly KeyedLock _owner;
        private readonly string _key;
        private Entry? _entry;

        public Releaser(KeyedLock owner, string key, Entry entry)
        {
            _owner = owner;
            _key = key;
            _entry = entry;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _entry, null) is not { } entry) return;
            entry.Gate.Release();
            _owner.Leave(_key, entry);
        }
    }
}
