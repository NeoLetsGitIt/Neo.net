using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Neo.Data.EntityFramework;

namespace Neo.World.Guild;

/// <summary>길드 (테이블 <c>NeoWorldGuilds</c>). 금고 골드는 여기 두지 않는다 — 원장(소유자 <c>guild:{Id}</c>)이 정본이다.</summary>
public sealed class NeoWorldGuild
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>대소문자를 무시한 고유 이름 (대문자, 고유 인덱스).</summary>
    public string NormalizedName { get; set; } = string.Empty;

    /// <summary>낙관적 동시성 토큰 (쓸 때마다 +1 — 길드원이 바뀌어도).</summary>
    public long Version { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>길드원 (테이블 <c>NeoWorldGuildMembers</c>) — 키가 캐릭터 ID 라 한 캐릭터는 길드 하나에만.</summary>
public sealed class NeoWorldGuildMember
{
    public string CharacterId { get; set; } = string.Empty;

    public Guid GuildId { get; set; }

    /// <summary>캐릭터의 계정 (접속 확인 — 월드 세션 잠금은 계정 단위).</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>캐릭터 이름 (들어올 때).</summary>
    public string Name { get; set; } = string.Empty;

    public byte Rank { get; set; }

    /// <summary>들어온 순서 (같은 길드 안).</summary>
    public int Seq { get; set; }

    public DateTime JoinedAtUtc { get; set; }
}

/// <summary>길드 테이블 모델.</summary>
public static class GuildStoreModel
{
    public const int NameMaxLength = 32;
    public const int CharacterIdMaxLength = 64;
    public const int UserIdMaxLength = 128;

    /// <summary>길드 테이블(<c>NeoWorldGuilds</c> · <c>NeoWorldGuildMembers</c>)을 DbContext 모델에 넣는다 (OnModelCreating 에서).</summary>
    public static ModelBuilder AddNeoWorldGuilds(this ModelBuilder builder)
    {
        builder.Entity<NeoWorldGuild>(b =>
        {
            b.ToTable("NeoWorldGuilds");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasIndex(x => x.NormalizedName).IsUnique();
        });
        builder.Entity<NeoWorldGuildMember>(b =>
        {
            b.ToTable("NeoWorldGuildMembers");
            b.HasKey(x => x.CharacterId);
            b.Property(x => x.CharacterId).HasMaxLength(CharacterIdMaxLength).ValueGeneratedNever();
            b.Property(x => x.UserId).IsRequired().HasMaxLength(UserIdMaxLength);
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameMaxLength);
            b.HasIndex(x => x.GuildId);
            b.HasOne<NeoWorldGuild>().WithMany().HasForeignKey(x => x.GuildId).OnDelete(DeleteBehavior.Cascade);
        });
        return builder;
    }

    internal static string Normalize(string name) => name.Trim().ToUpperInvariant();
}

/// <summary>EF Core 길드 저장소 (DB 엔진 4종 · SQLite). TContext 의 OnModelCreating 에 <c>modelBuilder.AddNeoWorldGuilds()</c>.</summary>
public sealed class EfGuildStore<TContext>(IServiceScopeFactory scopes, TimeProvider time) : IWorldGuildStore where TContext : DbContext
{
    public async Task<GuildCreateResult> CreateAsync(WorldGuild guild, CancellationToken cancellationToken = default)
    {
        var master = guild.Members.Single();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var normalized = GuildStoreModel.Normalize(guild.Name);
        if (await db.Set<NeoWorldGuildMember>().AnyAsync(m => m.CharacterId == master.CharacterId, cancellationToken).ConfigureAwait(false))
        {
            return GuildCreateResult.AlreadyInGuild;
        }

        if (await db.Set<NeoWorldGuild>().AnyAsync(g => g.NormalizedName == normalized, cancellationToken).ConfigureAwait(false))
        {
            return GuildCreateResult.NameTaken;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var id = Guid.ParseExact(guild.GuildId, "N");
        db.Set<NeoWorldGuild>().Add(new NeoWorldGuild { Id = id, Name = guild.Name, NormalizedName = normalized, Version = guild.Version, CreatedAtUtc = now, UpdatedAtUtc = now });
        db.Set<NeoWorldGuildMember>().Add(new NeoWorldGuildMember { CharacterId = master.CharacterId, GuildId = id, UserId = master.UserId, Name = master.Name, Rank = master.Rank, Seq = 0, JoinedAtUtc = now });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return GuildCreateResult.Created;
        }
        catch (DbUpdateException ex) when (EfStore.IsDuplicateKey(ex))
        {
            // 같은 이름 · 같은 캐릭터로 동시에 만들었다 — 어느 쪽인지 다시 본다
            await using var again = scopes.CreateAsyncScope();
            var fresh = again.ServiceProvider.GetRequiredService<TContext>();
            return await fresh.Set<NeoWorldGuildMember>().AnyAsync(m => m.CharacterId == master.CharacterId, cancellationToken).ConfigureAwait(false)
                ? GuildCreateResult.AlreadyInGuild
                : GuildCreateResult.NameTaken;
        }
    }

    public async Task<WorldGuild?> GetAsync(string guildId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParseExact(guildId, "N", out var id))
        {
            return null;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var row = await db.Set<NeoWorldGuild>().AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var members = await db.Set<NeoWorldGuildMember>().AsNoTracking().Where(m => m.GuildId == id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new WorldGuild
        {
            GuildId = guildId,
            Name = row.Name,
            Version = row.Version,
            Members = [.. members.OrderBy(m => m.Seq).ThenBy(m => m.JoinedAtUtc).Select(m => new WorldGuildMember(m.CharacterId, m.UserId, m.Name, m.Rank))],
        };
    }

    public async Task<string?> FindAsync(string characterId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var id = await db.Set<NeoWorldGuildMember>().AsNoTracking().Where(m => m.CharacterId == characterId).Select(m => (Guid?)m.GuildId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return id?.ToString("N");
    }

    public async Task<GuildWriteResult> WriteAsync(WorldGuild guild, long expectedVersion, CancellationToken cancellationToken = default)
    {
        if (guild.Version != expectedVersion + 1 || !Guid.TryParseExact(guild.GuildId, "N", out var id))
        {
            throw new ArgumentException("길드 버전은 저장된 버전 + 1 이어야 합니다.", nameof(guild));
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

                // 버전을 먼저 올린다 (UPDATE … WHERE Version = 읽은 버전) — 길드 행을 잠가 같은 길드의 쓰기를 줄 세운다.
                // 진 쪽은 잠금을 기다렸다가 0 행 → 충돌 (길드원 행을 함께 고치다 교착되지 않게, MySQL InnoDB)
                var now = time.GetUtcNow().UtcDateTime;
                var updated = await db.Set<NeoWorldGuild>()
                    .Where(g => g.Id == id && g.Version == expectedVersion)
                    .ExecuteUpdateAsync(u => u.SetProperty(g => g.Version, guild.Version).SetProperty(g => g.Name, guild.Name).SetProperty(g => g.UpdatedAtUtc, now), cancellationToken)
                    .ConfigureAwait(false);
                if (updated == 0)
                {
                    return GuildWriteResult.Conflict;
                }

                var members = await db.Set<NeoWorldGuildMember>().Where(m => m.GuildId == id).ToListAsync(cancellationToken).ConfigureAwait(false);
                var next = guild.Members.ToDictionary(m => m.CharacterId, StringComparer.Ordinal);
                foreach (var existing in members)
                {
                    if (!next.TryGetValue(existing.CharacterId, out var member))
                    {
                        db.Remove(existing);
                    }
                    else
                    {
                        existing.Rank = member.Rank;
                        existing.Name = member.Name;
                    }
                }

                var seq = members.Count == 0 ? 0 : members.Max(m => m.Seq) + 1;
                foreach (var member in guild.Members.Where(m => !members.Exists(e => e.CharacterId == m.CharacterId)))
                {
                    db.Set<NeoWorldGuildMember>().Add(new NeoWorldGuildMember { CharacterId = member.CharacterId, GuildId = id, UserId = member.UserId, Name = member.Name, Rank = member.Rank, Seq = seq++, JoinedAtUtc = now });
                }

                try
                {
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateException ex) when (EfStore.IsDuplicateKey(ex))
                {
                    return GuildWriteResult.Taken; // 들어올 캐릭터가 그 사이 다른 길드에 들어갔다 (길드원 키) — 버전도 되돌린다
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return GuildWriteResult.Ok;
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsDeadlock(ex))
        {
            return GuildWriteResult.Conflict; // DB 가 한쪽을 골라 되돌렸다 — 다시 읽고 다시
        }
    }

    /// <summary>DB 가 교착을 풀려고 이 트랜잭션을 되돌렸다 (MySQL · MariaDB "Deadlock found", SQL Server "deadlocked", PostgreSQL "deadlock detected").</summary>
    private static bool IsDeadlock(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e.Message.Contains("deadlock", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> DeleteAsync(string guildId, long expectedVersion, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParseExact(guildId, "N", out var id))
        {
            return false;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var deleted = await db.Set<NeoWorldGuild>().Where(g => g.Id == id && g.Version == expectedVersion).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            if (deleted == 0)
            {
                return false;
            }

            await db.Set<NeoWorldGuildMember>().Where(m => m.GuildId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }
}

/// <summary>프로세스 메모리 저장소 (개발 · 테스트 — 한 프로세스 안의 서버 여러 대가 같이 쓴다).</summary>
public sealed class InMemoryGuildStore : IWorldGuildStore
{
    private readonly Dictionary<string, WorldGuild> _guilds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _guildOf = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public Task<GuildCreateResult> CreateAsync(WorldGuild guild, CancellationToken cancellationToken = default)
    {
        var master = guild.Members.Single();
        lock (_gate)
        {
            if (_guildOf.ContainsKey(master.CharacterId))
            {
                return Task.FromResult(GuildCreateResult.AlreadyInGuild);
            }

            var normalized = GuildStoreModel.Normalize(guild.Name);
            if (_guilds.Values.Any(g => GuildStoreModel.Normalize(g.Name) == normalized))
            {
                return Task.FromResult(GuildCreateResult.NameTaken);
            }

            _guilds[guild.GuildId] = guild.Copy();
            _guildOf[master.CharacterId] = guild.GuildId;
            return Task.FromResult(GuildCreateResult.Created);
        }
    }

    public Task<WorldGuild?> GetAsync(string guildId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_guilds.TryGetValue(guildId, out var guild) ? guild.Copy() : null);
        }
    }

    public Task<string?> FindAsync(string characterId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_guildOf.TryGetValue(characterId, out var id) ? id : null);
        }
    }

    public Task<GuildWriteResult> WriteAsync(WorldGuild guild, long expectedVersion, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_guilds.TryGetValue(guild.GuildId, out var current) || current.Version != expectedVersion)
            {
                return Task.FromResult(GuildWriteResult.Conflict);
            }

            if (guild.Members.Any(m => _guildOf.TryGetValue(m.CharacterId, out var other) && other != guild.GuildId))
            {
                return Task.FromResult(GuildWriteResult.Taken);
            }

            foreach (var left in current.Members.Where(m => guild.Member(m.CharacterId) is null))
            {
                _guildOf.Remove(left.CharacterId);
            }

            foreach (var member in guild.Members)
            {
                _guildOf[member.CharacterId] = guild.GuildId;
            }

            _guilds[guild.GuildId] = guild.Copy();
            return Task.FromResult(GuildWriteResult.Ok);
        }
    }

    public Task<bool> DeleteAsync(string guildId, long expectedVersion, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_guilds.TryGetValue(guildId, out var current) || current.Version != expectedVersion)
            {
                return Task.FromResult(false);
            }

            _guilds.Remove(guildId);
            foreach (var member in current.Members)
            {
                _guildOf.Remove(member.CharacterId);
            }

            return Task.FromResult(true);
        }
    }
}
