using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Core.Results;
using Neo.World.Entry;

namespace Neo.World.Characters;

/// <summary>
/// 존 서버의 저장 (M4, <c>AddNeoWorld(...).AddEntry().AddPersistence()</c>): 입장 때 캐릭터를 읽고, 바뀐 캐릭터를 주기적으로 · 퇴장 · 존 이동 · kick ·
/// 재접속 유예 끝 · 정상 종료 때 저장한다. 골드 드롭은 모아 원장에 반영한다 (<see cref="IWorldEconomy"/>).
/// </summary>
public sealed class WorldPersistence
{
    private readonly ICharacterStore _store;
    private readonly WorldCharacterSaver _saver;
    private readonly LedgerWorldEconomy _economy;
    private readonly WorldPersistenceOptions _options;
    private readonly ILogger<WorldPersistence> _logger;

    internal WorldPersistence(ICharacterStore store, WorldCharacterSaver saver, LedgerWorldEconomy economy, IOptions<WorldOptions> options, ILogger<WorldPersistence> logger)
    {
        _store = store;
        _saver = saver;
        _economy = economy;
        _options = options.Value.Persistence;
        _logger = logger;
    }

    public IWorldEconomy Economy => _economy;

    public ICharacterStore Store => _store;

    internal WorldPersistenceOptions Options => _options;

    /// <summary>DB 에 쓴 횟수.</summary>
    public long SaveCount => _saver.SaveCount;

    internal void Start(string serverId)
    {
        _economy.ServerId = serverId;
        _saver.Start();
        _economy.Start();
    }

    internal async Task StopAsync()
    {
        await _economy.StopAsync().ConfigureAwait(false);
        await _saver.StopAsync().ConfigureAwait(false);
    }

    internal void Abandon()
    {
        _economy.Abandon();
        _saver.Abandon();
    }

    /// <summary>입장: 이 계정의 캐릭터면 읽는다 (아니면 null).</summary>
    internal async Task<WorldCharacterState?> LoadAsync(string userId, string characterId)
    {
        if (!Guid.TryParseExact(characterId, "N", out var id) && !Guid.TryParse(characterId, out id))
        {
            return null;
        }

        var record = await _store.GetAsync(id).ConfigureAwait(false);
        if (record is null || record.UserId != userId)
        {
            _logger.LogWarning("입장 거절: 캐릭터 {Character} 가 없거나 {UserId} 의 것이 아니다", characterId, userId);
            return null;
        }

        return new WorldCharacterState(record);
    }

    /// <summary>주기 저장 (대기열이 가득 차면 다음 간격에).</summary>
    /// <summary>주기 저장 대기열에 넣는다. 대기열이 가득 차 이번엔 못 넣었으면 false (다음 간격에 다시 — 경고는 부르는 쪽이 한 번에).</summary>
    internal bool SaveInBackground(WorldCharacterState state)
        => !state.IsDirty || state.Conflicted || state.Closed || _saver.TryEnqueue(state);

    internal void LogSkipped(int skipped, int total)
        => _logger.LogWarning("저장 대기열이 가득 찼다 — 캐릭터 {Skipped}/{Total} 명은 다음 간격에 저장 (Neo:World:Persistence:SaveQueueCapacity · DB 쓰기 속도)", skipped, total);

    /// <summary>퇴장 · 존 이동 · kick: 진행을 저장하고 모은 골드를 원장에 반영한다 (저장을 기다린다 — 최대 <see cref="WorldPersistenceOptions.SaveTimeout"/>).</summary>
    internal async Task<bool> LeaveAsync(WorldCharacterState state)
    {
        var saved = await _saver.SaveAsync(state, _options.SaveTimeout).ConfigureAwait(false);
        var flushed = await _economy.ReleaseAsync(state.CharacterId).ConfigureAwait(false);
        return saved && flushed;
    }
}

/// <summary>게이트웨이의 캐릭터 목록 · 만들기 · 지우기 (<c>MapNeoWorldCharacterEndpoints</c>).</summary>
public sealed class WorldCharacterService(ICharacterStore store, IWorldSessionStore sessions, IOptions<WorldOptions> options, Neo.World.Guild.IWorldGuildStore? guilds = null,
    Neo.World.Mail.IWorldMailService? mail = null, Neo.World.Auction.IWorldAuctionService? auctions = null)
{
    private readonly WorldOptions _world = options.Value;

    public Task<IReadOnlyList<CharacterRecord>> ListAsync(string userId, CancellationToken cancellationToken = default) => store.ListAsync(userId, cancellationToken);

    public async Task<Result<CharacterRecord>> CreateAsync(string userId, string? name, CancellationToken cancellationToken = default)
    {
        var persistence = _world.Persistence;
        var trimmed = name?.Trim();
        if (!persistence.IsValidName(trimmed))
        {
            return Error.Validation("이름이 올바르지 않습니다.", new Dictionary<string, string[]>
            {
                ["name"] = [$"이름은 글자 · 숫자 · '_' {persistence.NameMinLength}~{persistence.NameMaxLength}자입니다."],
            });
        }

        return await store.CreateAsync(userId, trimmed!, _world.Entry.DefaultMapId, -1, -1, persistence.MaxCharactersPerAccount, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>지운다. 월드에 접속해 있는(세션 잠금이 이 캐릭터) 동안은 409 — 존 서버가 저장하며 되살리지 않게.</summary>
    public async Task<Result> DeleteAsync(string userId, string characterId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(characterId, out var id))
        {
            return Error.NotFound(WorldCharacterErrors.NotFound, "캐릭터를 찾을 수 없습니다.");
        }

        var lease = await sessions.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        if (lease is not null && lease.CharacterId == id.ToString("N"))
        {
            return Error.Conflict(WorldCharacterErrors.Online, "월드에 접속해 있는 캐릭터는 지울 수 없습니다.");
        }

        if (guilds is not null && await guilds.FindAsync(id.ToString("N"), cancellationToken).ConfigureAwait(false) is not null)
        {
            return Error.Conflict(WorldCharacterErrors.InGuild, "길드에 있는 캐릭터는 지울 수 없습니다. 먼저 길드를 떠나세요.");
        }

        // 맡겨진 자산이 주인을 잃지 않게 (다른 계정의 캐릭터 ID 로는 이런 사정을 알려 주지 않는다)
        if ((mail is not null || auctions is not null) && (await store.GetAsync(id, cancellationToken).ConfigureAwait(false))?.UserId == userId)
        {
            if (auctions is not null && await auctions.IsInvolvedAsync(id.ToString("N"), cancellationToken).ConfigureAwait(false))
            {
                return Error.Conflict(WorldCharacterErrors.InAuction, "열린 경매에 올렸거나 입찰한 캐릭터는 지울 수 없습니다. 경매가 끝난 뒤에 지우세요.");
            }

            if (mail is not null && await mail.HasAttachmentsAsync(id.ToString("N"), cancellationToken).ConfigureAwait(false))
            {
                return Error.Conflict(WorldCharacterErrors.HasMail, "받지 않은 우편 첨부가 있는 캐릭터는 지울 수 없습니다. 먼저 첨부를 받으세요.");
            }
        }

        return await store.DeleteAsync(userId, id, cancellationToken).ConfigureAwait(false)
            ? Result.Success()
            : Error.NotFound(WorldCharacterErrors.NotFound, "캐릭터를 찾을 수 없습니다.");
    }
}

/// <summary>캐릭터 테이블로 소유를 확인하고 마지막 위치로 들인다 (<see cref="DefaultWorldCharacterResolver"/> 대신).</summary>
public sealed class StoreWorldCharacterResolver(ICharacterStore store, IOptions<WorldOptions> options) : IWorldCharacterResolver
{
    public async Task<WorldCharacter?> ResolveAsync(string userId, string characterId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(characterId, out var id))
        {
            return null;
        }

        var record = await store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (record is null || record.UserId != userId)
        {
            return null;
        }

        var map = record.MapId is > 0 and <= ushort.MaxValue ? (ushort)record.MapId : options.Value.Entry.DefaultMapId;
        return record.X >= 0 && record.Z >= 0
            ? new WorldCharacter(record.CharacterId, map, record.X, record.Z, record.Name)
            : new WorldCharacter(record.CharacterId, map, Name: record.Name); // 처음 들어가는 캐릭터 — 맵의 입장 위치
    }
}
