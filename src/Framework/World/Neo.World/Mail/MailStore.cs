using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Data.EntityFramework;
using Neo.Economy;
using Neo.World.Characters;
using Neo.World.Protocol;

namespace Neo.World.Mail;

/// <summary>
/// 우편 (테이블 <c>NeoWorldMails</c>). 받지 않은 첨부의 실물은 원장(소유자 <c>mail:{받는 캐릭터}</c>)에 있고, 이 행의 첨부는 그중 이 우편의 몫이다 —
/// 둘은 언제나 원장 작업 하나(같은 트랜잭션)로 함께 바뀐다.
/// </summary>
public sealed class NeoWorldMail
{
    public Guid Id { get; set; }

    public string RecipientId { get; set; } = string.Empty;

    public string RecipientName { get; set; } = string.Empty;

    public byte Kind { get; set; }

    /// <summary>보낸 캐릭터 (플레이어 우편만 — 만료되면 돌려보낸다).</summary>
    public string? SenderId { get; set; }

    public string SenderName { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    public long Gold { get; set; }

    /// <summary>첨부 아이템 (JSON: 원장 코드 → 개수).</summary>
    public string Items { get; set; } = "{}";

    /// <summary>받지 않은 첨부가 있다.</summary>
    public bool HasAttachments { get; set; }

    public bool IsRead { get; set; }

    public string AboutCode { get; set; } = string.Empty;

    public long AboutCount { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>만료 (null = 만료 없음 — 첨부를 받을 때까지).</summary>
    public DateTime? ExpiresAtUtc { get; set; }

    /// <summary>낙관적 동시성 토큰.</summary>
    public long Version { get; set; }

    internal WorldAssets Assets => new(Gold, JsonSerializer.Deserialize<Dictionary<string, long>>(Items) ?? []);

    /// <summary>새 우편. 첨부가 있는 경매 · 시스템 우편은 받을 때까지 만료되지 않는다.</summary>
    internal static NeoWorldMail Create(Guid id, byte kind, string recipientId, string recipientName, WorldAssets assets, DateTime now, TimeSpan lifetime) => new()
    {
        Id = id,
        Kind = kind,
        RecipientId = recipientId,
        RecipientName = recipientName,
        Gold = assets.Gold,
        Items = JsonSerializer.Serialize(assets.Items),
        HasAttachments = !assets.IsEmpty,
        CreatedAtUtc = now,
        ExpiresAtUtc = kind == MailKinds.Player || assets.IsEmpty ? now + lifetime : null,
        Version = 1,
    };

    internal WorldMail ToMail() => new()
    {
        MailId = Id.ToString("N"),
        Kind = Kind,
        FromName = SenderName,
        Subject = Subject,
        Body = Body,
        Assets = Assets,
        Claimable = HasAttachments,
        Read = IsRead,
        CreatedAtUtc = CreatedAtUtc,
        ExpiresAtUtc = ExpiresAtUtc,
        AboutCode = AboutCode,
        AboutCount = AboutCount,
    };
}

/// <summary>우편 테이블 모델.</summary>
public static class MailStoreModel
{
    public const int SubjectMaxLength = 100;
    public const int BodyMaxLength = 1000;
    private const int IdMaxLength = 64;
    private const int NameMaxLength = 32;

    /// <summary>우편 테이블(<c>NeoWorldMails</c>)을 DbContext 모델에 넣는다 (OnModelCreating 에서 — 원장 <c>AddNeoEconomy()</c> 과 같은 DbContext 에).</summary>
    public static ModelBuilder AddNeoWorldMail(this ModelBuilder builder)
    {
        builder.Entity<NeoWorldMail>(b =>
        {
            b.ToTable("NeoWorldMails");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.RecipientId).IsRequired().HasMaxLength(IdMaxLength);
            b.Property(x => x.RecipientName).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(x => x.SenderId).HasMaxLength(IdMaxLength);
            b.Property(x => x.SenderName).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(x => x.Subject).IsRequired().HasMaxLength(SubjectMaxLength);
            b.Property(x => x.Body).IsRequired().HasMaxLength(BodyMaxLength);
            b.Property(x => x.Items).IsRequired().HasMaxLength(2000);
            b.Property(x => x.AboutCode).IsRequired().HasMaxLength(64);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasIndex(x => new { x.RecipientId, x.CreatedAtUtc });
            b.HasIndex(x => x.ExpiresAtUtc);
        });
        return builder;
    }
}

/// <summary>우편 — 존 서버 · 게이트웨이 · 게임 코드(운영 지급)가 쓴다. 코드는 <see cref="MailResultCodes"/>.</summary>
public interface IWorldMailService
{
    /// <summary>플레이어 우편: 첨부 + 우편값(없앤다)을 보낸 캐릭터에서 빼고 우편 행을 함께 저장한다. <paramref name="mailId"/> 가 참조 ID — 다시 보내도 한 통.</summary>
    Task<byte> SendAsync(WorldMailDraft draft, Guid mailId, CancellationToken cancellationToken = default);

    /// <summary>시스템 우편 (보상 · 보전). 첨부는 새로 만들어 낸다. 같은 <paramref name="mailId"/> 로 다시 불러도 한 통.</summary>
    Task<byte> SendSystemAsync(string recipientId, string recipientName, string subject, string body, WorldAssets assets, Guid mailId, CancellationToken cancellationToken = default);

    Task<WorldMailbox> ListAsync(string characterId, int take, CancellationToken cancellationToken = default);

    Task<int> CountUnreadAsync(string characterId, CancellationToken cancellationToken = default);

    /// <summary>이 캐릭터가 받은 우편 (없으면 null).</summary>
    Task<WorldMail?> GetAsync(string characterId, string mailId, CancellationToken cancellationToken = default);

    Task MarkReadAsync(string characterId, string mailId, CancellationToken cancellationToken = default);

    /// <summary>첨부를 모두 캐릭터에게 옮기고 받음으로 표시한다 (원장 작업 하나). 서버 여러 대가 동시에 해도 한 번만.</summary>
    Task<(byte Code, WorldAssets Assets)> ClaimAsync(string characterId, string mailId, CancellationToken cancellationToken = default);

    Task<byte> DeleteAsync(string characterId, string mailId, CancellationToken cancellationToken = default);

    /// <summary>받지 않은 첨부가 있다 (캐릭터를 지우기 전에 본다).</summary>
    Task<bool> HasAttachmentsAsync(string characterId, CancellationToken cancellationToken = default);

    /// <summary>만료된 우편을 지우거나 돌려보낸다. 새 우편(반송)을 받은 캐릭터 ID 들. 서버 여러 대가 동시에 불러도 된다.</summary>
    Task<IReadOnlyList<string>> SweepAsync(int max = 100, CancellationToken cancellationToken = default);
}

/// <summary>EF Core 우편 (DB 엔진 4종 · SQLite). TContext 는 원장과 같은 DbContext — 우편 행과 원장을 한 트랜잭션으로 쓴다.</summary>
public sealed class EfMailService<TContext>(
    IServiceScopeFactory scopes, ILedgerService ledger, IOptions<WorldOptions> options, TimeProvider time, ILogger<EfMailService<TContext>> logger, ICharacterStore? characters = null)
    : IWorldMailService where TContext : DbContext
{
    private WorldMailOptions Options => options.Value.Mail;

    private string GoldCode => options.Value.Persistence.GoldCode;

    public async Task<byte> SendAsync(WorldMailDraft draft, Guid mailId, CancellationToken cancellationToken = default)
    {
        if (await CountAsync(draft.RecipientId, cancellationToken).ConfigureAwait(false) >= Options.MailboxSize)
        {
            return MailResultCodes.MailboxFull;
        }

        var mail = NeoWorldMail.Create(mailId, MailKinds.Player, draft.RecipientId, draft.RecipientName, draft.Assets, Now, Options.Lifetime);
        mail.SenderId = draft.SenderId;
        mail.SenderName = draft.SenderName;
        mail.Subject = draft.Subject;
        mail.Body = draft.Body;
        var moves = new WorldAssetMoves()
            .Move(draft.SenderId, WorldMailOptions.Owner(draft.RecipientId), GoldCode, draft.Assets)
            .Move(draft.SenderId, null, GoldCode, new WorldAssets(Options.Postage, WorldAssets.None.Items));
        return await SaveNewAsync(mail, moves, draft.SenderId, cancellationToken).ConfigureAwait(false);
    }

    public Task<byte> SendSystemAsync(string recipientId, string recipientName, string subject, string body, WorldAssets assets, Guid mailId, CancellationToken cancellationToken = default)
    {
        var mail = NeoWorldMail.Create(mailId, MailKinds.System, recipientId, recipientName, assets, Now, Options.Lifetime);
        mail.Subject = subject;
        mail.Body = body;
        return SaveNewAsync(mail, new WorldAssetMoves().Move(null, WorldMailOptions.Owner(recipientId), GoldCode, assets), WorldMailOptions.Owner(recipientId), cancellationToken);
    }

    private async Task<byte> SaveNewAsync(NeoWorldMail mail, WorldAssetMoves moves, string owner, CancellationToken cancellationToken)
    {
        if (moves.IsEmpty)
        {
            // 옮길 것이 없다 (첨부 · 우편값 없음) — 행만
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TContext>();
            db.Set<NeoWorldMail>().Add(mail);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException ex) when (EfStore.IsDuplicateKey(ex))
            {
                // 같은 우편을 이미 보냈다
            }

            return MailResultCodes.Ok;
        }

        var operation = moves.ToOperation(owner, WorldLedgerReasons.Mail, $"mail-send:{mail.Id:N}", (db, _) =>
        {
            db.Set<NeoWorldMail>().Add(mail);
            return Task.CompletedTask;
        });
        return Code(await WorldLedger.ApplyAsync(ledger, operation, Options.LedgerAttempts, logger, cancellationToken).ConfigureAwait(false));
    }

    public async Task<WorldMailbox> ListAsync(string characterId, int take, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var mine = scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>().AsNoTracking().Where(m => m.RecipientId == characterId);
        var rows = await mine.OrderByDescending(m => m.CreatedAtUtc).ThenBy(m => m.Id).Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);
        var total = rows.Count < take ? rows.Count : await mine.CountAsync(cancellationToken).ConfigureAwait(false);
        var unread = rows.Count < take ? rows.Count(m => !m.IsRead) : await mine.CountAsync(m => !m.IsRead, cancellationToken).ConfigureAwait(false);
        return new WorldMailbox([.. rows.Select(m => m.ToMail())], total, unread);
    }

    public async Task<int> CountUnreadAsync(string characterId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>().CountAsync(m => m.RecipientId == characterId && !m.IsRead, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorldMail?> GetAsync(string characterId, string mailId, CancellationToken cancellationToken = default)
        => (await FindAsync(characterId, mailId, cancellationToken).ConfigureAwait(false))?.ToMail();

    public async Task MarkReadAsync(string characterId, string mailId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParseExact(mailId, "N", out var id))
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>()
            .Where(m => m.Id == id && m.RecipientId == characterId && !m.IsRead)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.IsRead, true), cancellationToken).ConfigureAwait(false);
    }

    public async Task<(byte Code, WorldAssets Assets)> ClaimAsync(string characterId, string mailId, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(characterId, mailId, cancellationToken).ConfigureAwait(false) is not { } mail)
        {
            return (MailResultCodes.NotFound, WorldAssets.None);
        }

        if (!mail.HasAttachments)
        {
            return (MailResultCodes.NothingToClaim, WorldAssets.None);
        }

        var owner = WorldMailOptions.Owner(characterId);
        var expires = mail.ExpiresAtUtc ?? Now + Options.Lifetime;

        // 참조 ID 는 요청마다 다르다 — 한 번만 받는 것은 우편 행(버전)이 지킨다. 다른 서버가 먼저 받았으면 Changed
        var operation = new WorldAssetMoves().Move(owner, characterId, GoldCode, mail.Assets)
            .ToOperation(owner, WorldLedgerReasons.Mail, $"mail-claim:{mail.Id:N}:{Guid.NewGuid():N}", async (db, ct) =>
            {
                var row = await LoadAsync(db, mail, ct).ConfigureAwait(false);
                row.HasAttachments = false;
                row.IsRead = true;
                row.ExpiresAtUtc = expires;
                row.Version++;
            });
        return await WorldLedger.ApplyAsync(ledger, operation, Options.LedgerAttempts, logger, cancellationToken).ConfigureAwait(false) switch
        {
            WorldLedgerOutcome.Applied => (MailResultCodes.Ok, mail.Assets),
            WorldLedgerOutcome.Changed => (MailResultCodes.NothingToClaim, WorldAssets.None),

            // 다른 요청이 먼저 받으면 원장은 행보다 우편 보관의 잔액 부족을 먼저 볼 수 있다
            WorldLedgerOutcome.Insufficient when await FindAsync(characterId, mailId, cancellationToken).ConfigureAwait(false) is not { HasAttachments: true } => (MailResultCodes.NothingToClaim, WorldAssets.None),
            _ => (MailResultCodes.Busy, WorldAssets.None),
        };
    }

    public async Task<byte> DeleteAsync(string characterId, string mailId, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(characterId, mailId, cancellationToken).ConfigureAwait(false) is not { } mail)
        {
            return MailResultCodes.NotFound;
        }

        await using var scope = scopes.CreateAsyncScope();
        var deleted = await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>()
            .Where(m => m.Id == mail.Id && m.RecipientId == characterId && !m.HasAttachments)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return deleted > 0 ? MailResultCodes.Ok : MailResultCodes.HasAttachments;
    }

    public async Task<bool> HasAttachmentsAsync(string characterId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>().AnyAsync(m => m.RecipientId == characterId && m.HasAttachments, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> SweepAsync(int max = 100, CancellationToken cancellationToken = default)
    {
        var now = Now;
        List<NeoWorldMail> expired;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var mails = scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>();
            await mails.Where(m => m.ExpiresAtUtc <= now && !m.HasAttachments).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            expired = await mails.AsNoTracking().Where(m => m.ExpiresAtUtc <= now && m.HasAttachments).OrderBy(m => m.ExpiresAtUtc).Take(max).ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        var returned = new List<string>();
        foreach (var mail in expired)
        {
            if (await ReturnAsync(mail, cancellationToken).ConfigureAwait(false))
            {
                returned.Add(mail.SenderId!);
            }
        }

        return returned;
    }

    /// <summary>받지 않은 플레이어 우편을 보낸 사람에게 (같은 행이 받는 사람만 바뀐다). 보낸 사람이 없으면 받을 때까지 그대로 둔다.</summary>
    private async Task<bool> ReturnAsync(NeoWorldMail mail, CancellationToken cancellationToken)
    {
        var sender = mail.SenderId;
        var exists = sender is not null && (characters is null || (Guid.TryParseExact(sender, "N", out var id) && await characters.GetAsync(id, cancellationToken).ConfigureAwait(false) is not null));
        if (mail.Kind != MailKinds.Player || !exists)
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>()
                .Where(m => m.Id == mail.Id && m.Version == mail.Version)
                .ExecuteUpdateAsync(u => u.SetProperty(m => m.ExpiresAtUtc, (DateTime?)null).SetProperty(m => m.Version, mail.Version + 1), cancellationToken).ConfigureAwait(false);
            return false;
        }

        var from = WorldMailOptions.Owner(mail.RecipientId);
        var now = Now;
        var operation = new WorldAssetMoves().Move(from, WorldMailOptions.Owner(sender!), GoldCode, mail.Assets)
            .ToOperation(from, WorldLedgerReasons.Mail, $"mail-return:{mail.Id:N}", async (db, ct) =>
            {
                var row = await LoadAsync(db, mail, ct).ConfigureAwait(false);
                (row.RecipientId, row.RecipientName, row.SenderId, row.SenderName) = (sender!, mail.SenderName, null, mail.RecipientName);
                row.Kind = MailKinds.Returned;
                row.IsRead = false;
                row.CreatedAtUtc = now;
                row.ExpiresAtUtc = null;
                row.Version++;
            });
        return await WorldLedger.ApplyAsync(ledger, operation, Options.LedgerAttempts, logger, cancellationToken).ConfigureAwait(false) == WorldLedgerOutcome.Applied;
    }

    /// <summary>원장과 함께 저장할 우편 행 — 읽은 뒤 바뀌었으면 <see cref="WorldRowChangedException"/>.</summary>
    private static async Task<NeoWorldMail> LoadAsync(DbContext db, NeoWorldMail seen, CancellationToken cancellationToken)
        => await db.Set<NeoWorldMail>().FirstOrDefaultAsync(m => m.Id == seen.Id, cancellationToken).ConfigureAwait(false) is { HasAttachments: true } row && row.Version == seen.Version
            ? row
            : throw new WorldRowChangedException();

    private async Task<NeoWorldMail?> FindAsync(string characterId, string mailId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(mailId, "N", out var id))
        {
            return null;
        }

        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>().AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == id && m.RecipientId == characterId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> CountAsync(string characterId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldMail>().CountAsync(m => m.RecipientId == characterId, cancellationToken).ConfigureAwait(false);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private static byte Code(WorldLedgerOutcome outcome) => outcome switch
    {
        WorldLedgerOutcome.Applied or WorldLedgerOutcome.Replayed => MailResultCodes.Ok,
        WorldLedgerOutcome.Insufficient => MailResultCodes.NotOwned,
        _ => MailResultCodes.Busy,
    };
}
