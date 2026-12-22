using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Results;
using Neo.Data.EntityFramework;

namespace Neo.World.Characters;

/// <summary>캐릭터 저장소 — 게이트웨이(목록 · 만들기 · 지우기 · 소유 확인)와 존 서버(입장 때 읽기 · 지연 저장)가 쓴다.</summary>
public interface ICharacterStore
{
    Task<IReadOnlyList<CharacterRecord>> ListAsync(string userId, CancellationToken cancellationToken = default);

    Task<CharacterRecord?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>이름으로 찾는다 (대소문자 무시 — 우편 받는 사람, M10). 없으면 null.</summary>
    Task<CharacterRecord?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>만든다. 이름이 이미 있으면 409 <see cref="WorldCharacterErrors.NameTaken"/>, 계정 상한이면 409 <see cref="WorldCharacterErrors.Limit"/>.</summary>
    Task<Result<CharacterRecord>> CreateAsync(string userId, string name, int mapId, float x, float z, int maxPerAccount, CancellationToken cancellationToken = default);

    /// <summary>이 계정의 캐릭터를 지운다. 없으면 false.</summary>
    Task<bool> DeleteAsync(string userId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>버전이 같을 때만 쓰고 버전을 1 올린다 (다르면 <see cref="CharacterSaveStatus.Conflict"/> — 덮어쓰지 않는다).</summary>
    Task<CharacterSaveResult> SaveAsync(CharacterSnapshot snapshot, CancellationToken cancellationToken = default);
}

/// <summary>EF Core 저장소 (DB 엔진 4종 · SQLite). TContext 의 OnModelCreating 에 <c>modelBuilder.AddNeoWorldCharacters()</c>.</summary>
public sealed class EfCharacterStore<TContext>(IServiceScopeFactory scopes, TimeProvider time) : ICharacterStore where TContext : DbContext
{
    public async Task<IReadOnlyList<CharacterRecord>> ListAsync(string userId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var rows = await db.Set<NeoWorldCharacter>().AsNoTracking().Where(c => c.UserId == userId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Name, StringComparer.Ordinal).Select(CharacterRecord.From).ToList();
    }

    public async Task<CharacterRecord?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var row = await db.Set<NeoWorldCharacter>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken).ConfigureAwait(false);
        return row is null ? null : CharacterRecord.From(row);
    }

    public async Task<CharacterRecord?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var normalized = WorldCharacterModel.Normalize(name);
        var row = await db.Set<NeoWorldCharacter>().AsNoTracking().FirstOrDefaultAsync(c => c.NormalizedName == normalized, cancellationToken).ConfigureAwait(false);
        return row is null ? null : CharacterRecord.From(row);
    }

    public async Task<Result<CharacterRecord>> CreateAsync(string userId, string name, int mapId, float x, float z, int maxPerAccount, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var set = db.Set<NeoWorldCharacter>();
        var normalized = WorldCharacterModel.Normalize(name);
        if (await set.CountAsync(c => c.UserId == userId, cancellationToken).ConfigureAwait(false) >= maxPerAccount)
        {
            return Error.Conflict(WorldCharacterErrors.Limit, $"계정당 캐릭터는 {maxPerAccount}개까지입니다.");
        }

        if (await set.AnyAsync(c => c.NormalizedName == normalized, cancellationToken).ConfigureAwait(false))
        {
            return Error.Conflict(WorldCharacterErrors.NameTaken, "이미 있는 이름입니다.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        var entity = new NeoWorldCharacter
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = name.Trim(),
            NormalizedName = normalized,
            MapId = mapId,
            X = x,
            Z = z,
            Level = 1,
            Progress = "{}",
            Version = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        set.Add(entity);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (EfStore.IsDuplicateKey(ex))
        {
            return Error.Conflict(WorldCharacterErrors.NameTaken, "이미 있는 이름입니다."); // 같은 이름을 동시에 만들었다 (고유 인덱스)
        }

        return Result.Success(CharacterRecord.From(entity));
    }

    public async Task<bool> DeleteAsync(string userId, Guid id, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await db.Set<NeoWorldCharacter>().Where(c => c.Id == id && c.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<CharacterSaveResult> SaveAsync(CharacterSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var set = db.Set<NeoWorldCharacter>();
        var now = time.GetUtcNow().UtcDateTime;
        var next = snapshot.ExpectedVersion + 1;

        // 조건부 UPDATE 한 번 — 읽은 버전과 같을 때만 (엔진 4종 · SQLite 모두 같은 SQL 모양)
        var updated = await set.Where(c => c.Id == snapshot.Id && c.Version == snapshot.ExpectedVersion)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.MapId, snapshot.MapId)
                .SetProperty(c => c.X, snapshot.X)
                .SetProperty(c => c.Z, snapshot.Z)
                .SetProperty(c => c.Level, snapshot.Level)
                .SetProperty(c => c.Exp, snapshot.Exp)
                .SetProperty(c => c.Progress, snapshot.Progress)
                .SetProperty(c => c.Version, next)
                .SetProperty(c => c.UpdatedAtUtc, now), cancellationToken).ConfigureAwait(false);
        if (updated > 0)
        {
            return new CharacterSaveResult(CharacterSaveStatus.Saved, next);
        }

        var current = await set.AsNoTracking().Where(c => c.Id == snapshot.Id).Select(c => (long?)c.Version).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return current is null
            ? new CharacterSaveResult(CharacterSaveStatus.NotFound, 0)
            : new CharacterSaveResult(CharacterSaveStatus.Conflict, current.Value);
    }
}

/// <summary>프로세스 메모리 저장소 (개발 · 테스트, 서버 1대).</summary>
public sealed class InMemoryCharacterStore(TimeProvider? time = null) : ICharacterStore
{
    private readonly ConcurrentDictionary<Guid, CharacterRecord> _rows = new();
    private readonly Lock _gate = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public Task<IReadOnlyList<CharacterRecord>> ListAsync(string userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CharacterRecord>>(_rows.Values.Where(c => c.UserId == userId).OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Name, StringComparer.Ordinal).ToList());

    public Task<CharacterRecord?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => Task.FromResult(_rows.TryGetValue(id, out var row) ? row : null);

    public Task<CharacterRecord?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalized = WorldCharacterModel.Normalize(name);
        return Task.FromResult(_rows.Values.FirstOrDefault(c => WorldCharacterModel.Normalize(c.Name) == normalized));
    }

    public Task<Result<CharacterRecord>> CreateAsync(string userId, string name, int mapId, float x, float z, int maxPerAccount, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_rows.Values.Count(c => c.UserId == userId) >= maxPerAccount)
            {
                return Task.FromResult<Result<CharacterRecord>>(Error.Conflict(WorldCharacterErrors.Limit, $"계정당 캐릭터는 {maxPerAccount}개까지입니다."));
            }

            var normalized = WorldCharacterModel.Normalize(name);
            if (_rows.Values.Any(c => WorldCharacterModel.Normalize(c.Name) == normalized))
            {
                return Task.FromResult<Result<CharacterRecord>>(Error.Conflict(WorldCharacterErrors.NameTaken, "이미 있는 이름입니다."));
            }

            var now = _time.GetUtcNow().UtcDateTime;
            var row = new CharacterRecord { Id = Guid.NewGuid(), UserId = userId, Name = name.Trim(), MapId = mapId, X = x, Z = z, Version = 1, CreatedAtUtc = now, UpdatedAtUtc = now };
            _rows[row.Id] = row;
            return Task.FromResult(Result.Success(row));
        }
    }

    public Task<bool> DeleteAsync(string userId, Guid id, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_rows.TryGetValue(id, out var row) && row.UserId == userId && _rows.TryRemove(id, out _));
        }
    }

    public Task<CharacterSaveResult> SaveAsync(CharacterSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_rows.TryGetValue(snapshot.Id, out var row))
            {
                return Task.FromResult(new CharacterSaveResult(CharacterSaveStatus.NotFound, 0));
            }

            if (row.Version != snapshot.ExpectedVersion)
            {
                return Task.FromResult(new CharacterSaveResult(CharacterSaveStatus.Conflict, row.Version));
            }

            var next = row.Version + 1;
            _rows[row.Id] = row with
            {
                MapId = snapshot.MapId,
                X = snapshot.X,
                Z = snapshot.Z,
                Level = snapshot.Level,
                Exp = snapshot.Exp,
                Progress = snapshot.Progress,
                Version = next,
                UpdatedAtUtc = _time.GetUtcNow().UtcDateTime,
            };
            return Task.FromResult(new CharacterSaveResult(CharacterSaveStatus.Saved, next));
        }
    }
}
