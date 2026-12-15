namespace Neo.Infrastructure.Idempotency;

/// <summary>
/// 멱등 키 하나의 기록. 처리 중이면 <see cref="Completed"/> 가 false, 끝났으면 저장한 응답을 담는다.
/// </summary>
public sealed class IdempotencyRecord
{
    /// <summary>요청 지문 (메서드 · 경로 · 쿼리 · 본문의 SHA-256). 같은 키로 다른 요청이 오면 지문이 다르다.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>처리가 끝나 응답이 저장됐다. false 면 아직 처리 중.</summary>
    public bool Completed { get; set; }

    /// <summary>처리 중 표시를 만든 쪽 (그 쪽만 완료 · 해제할 수 있다).</summary>
    public string? Owner { get; set; }

    public int StatusCode { get; set; }

    public string? ContentType { get; set; }

    /// <summary>되돌려 줄 응답 헤더 (ETag · Location 등).</summary>
    public Dictionary<string, string>? Headers { get; set; }

    /// <summary>응답 본문. 너무 커서 저장하지 않았으면 null 이고 <see cref="BodyOmitted"/> 가 true.</summary>
    public byte[]? Body { get; set; }

    public bool BodyOmitted { get; set; }
}

/// <summary>
/// <see cref="IIdempotencyStore.TryBeginAsync"/> 의 결과. 처리 권한을 얻었으면 <see cref="Token"/> 이 있고,
/// 이미 같은 키의 기록이 있으면 <see cref="Existing"/> 이 있다 (처리 중이거나 끝난 기록).
/// </summary>
public sealed record IdempotencyBeginResult(string? Token, IdempotencyRecord? Existing)
{
    public bool Acquired => Token is not null;
}

/// <summary>
/// 멱등 키 저장소 (Idempotency-Key). 같은 키의 요청이 동시에 와도 한 요청만 처리 권한을 얻는다.
/// 기본은 프로세스 메모리 (<see cref="InMemoryIdempotencyStore"/> — 서버 1대), AddNeoRedis 가 Redis 구현으로 교체한다 (여러 대).
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// 키가 비어 있으면 "처리 중" 기록을 만들고 처리 권한(토큰)을 준다. 처리 중 기록은 <paramref name="lockTtl"/> 이 지나면 사라진다
    /// (처리하던 서버가 죽어도 키가 영원히 막히지 않게). 이미 기록이 있으면 그 기록을 돌려준다.
    /// </summary>
    Task<IdempotencyBeginResult> TryBeginAsync(string key, string fingerprint, TimeSpan lockTtl, CancellationToken cancellationToken = default);

    /// <summary>처리 권한을 가진 쪽이 응답을 저장한다 (<paramref name="ttl"/> 동안 같은 키의 요청에 이 응답을 돌려준다). 권한을 잃었으면 false.</summary>
    Task<bool> CompleteAsync(string key, string token, IdempotencyRecord record, TimeSpan ttl, CancellationToken cancellationToken = default);

    /// <summary>처리 중 기록을 지운다 (실패한 요청 — 같은 키로 다시 처리할 수 있게).</summary>
    Task ReleaseAsync(string key, string token, CancellationToken cancellationToken = default);
}

/// <summary>프로세스 메모리 구현. 서버가 여러 대면 AddNeoRedis 로 Redis 구현을 쓴다.</summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly Dictionary<string, (IdempotencyRecord Record, DateTime ExpiresAtUtc)> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private int _writes;

    public InMemoryIdempotencyStore() : this(TimeProvider.System)
    {
    }

    public InMemoryIdempotencyStore(TimeProvider time) => _time = time;

    public int Count
    {
        get
        {
            lock (_entries) return _entries.Count;
        }
    }

    public Task<IdempotencyBeginResult> TryBeginAsync(string key, string fingerprint, TimeSpan lockTtl, CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        lock (_entries)
        {
            if (_entries.TryGetValue(key, out var entry) && entry.ExpiresAtUtc > now)
                return Task.FromResult(new IdempotencyBeginResult(null, Copy(entry.Record)));

            var token = Guid.NewGuid().ToString("N");
            _entries[key] = (new IdempotencyRecord { Fingerprint = fingerprint, Owner = token }, now.Add(lockTtl));
            SweepIfDue(now);
            return Task.FromResult(new IdempotencyBeginResult(token, null));
        }
    }

    public Task<bool> CompleteAsync(string key, string token, IdempotencyRecord record, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        lock (_entries)
        {
            if (!_entries.TryGetValue(key, out var entry) || entry.Record.Owner != token || entry.Record.Completed) return Task.FromResult(false);
            var stored = Copy(record);
            stored.Completed = true;
            stored.Owner = null;
            _entries[key] = (stored, now.Add(ttl));
            return Task.FromResult(true);
        }
    }

    public Task ReleaseAsync(string key, string token, CancellationToken cancellationToken = default)
    {
        lock (_entries)
        {
            if (_entries.TryGetValue(key, out var entry) && entry.Record.Owner == token && !entry.Record.Completed) _entries.Remove(key);
        }

        return Task.CompletedTask;
    }

    private void SweepIfDue(DateTime now)
    {
        if (++_writes % 256 != 0) return;
        foreach (var expired in _entries.Where(e => e.Value.ExpiresAtUtc <= now).Select(e => e.Key).ToList()) _entries.Remove(expired);
    }

    private static IdempotencyRecord Copy(IdempotencyRecord r) => new()
    {
        Fingerprint = r.Fingerprint,
        Completed = r.Completed,
        Owner = r.Owner,
        StatusCode = r.StatusCode,
        ContentType = r.ContentType,
        Headers = r.Headers is null ? null : new Dictionary<string, string>(r.Headers, StringComparer.OrdinalIgnoreCase),
        Body = r.Body,
        BodyOmitted = r.BodyOmitted,
    };
}
