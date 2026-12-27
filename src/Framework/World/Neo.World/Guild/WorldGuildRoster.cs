using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Protocol;

namespace Neo.World.Guild;

/// <summary>
/// 이 서버에 길드원이 있는 길드들: 바뀐 길드를 버전 순서로 반영하고 이 서버 · 다른 서버의 길드원에게 알린다 (상태 · 접속 · 채팅 · 금고 잔액).
/// 저장소에 쓰지는 않는다 — 그것은 <see cref="WorldGuildFeature"/> 가 한다.
/// </summary>
internal sealed class WorldGuildRoster(WorldFeatureContext context, WorldPersistence persistence, IWorldGuildStore store, IWorldSessionStore sessions, WorldUserRouter router, ILogger logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, WorldGuild> _guilds = new();
    private readonly WorldVersionMap _versions = new(context.Time);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sends = new();
    private readonly Lock _gate = new();

    private WorldPlayers Players { get; } = context.Players;

    private string ServerId => Players.ServerId;

    /// <summary>이 서버가 쓴 길드가 바뀌었다: 길드 ID, 동작.</summary>
    public event Action<string, byte>? Changed;

    public void Register(WorldFeatureRegistry registry)
    {
        foreach (var kind in new[] { WorldBusMessageKind.GuildChanged, WorldBusMessageKind.GuildChat, WorldBusMessageKind.GuildPresence, WorldBusMessageKind.GuildBank })
        {
            registry.OnBus(kind, OnBusMessage);
        }
    }

    /// <summary>이 서버에 있는 사용자 캐릭터의 길드 (모르면 null).</summary>
    public WorldGuild? Of(string userId)
        => Players.TryGet(userId, out var player) && player.GuildId is { } id && _guilds.TryGetValue(id, out var guild) ? guild.Copy() : null;

    /// <summary>이 캐릭터의 길드 ID — 붙어 있으면 그것, 아니면 저장소에서.</summary>
    public async Task<string?> IdOfAsync(WorldPlayer player)
        => player.GuildId ?? await store.FindAsync(player.CharacterId).ConfigureAwait(false);

    public async Task<WorldGuild?> CurrentAsync(WorldPlayer player)
        => await IdOfAsync(player).ConfigureAwait(false) is { } guildId ? await store.GetAsync(guildId).ConfigureAwait(false) : null;

    public void SendResult(WorldPlayer player, byte action, byte code, string name)
        => Players.Send(player, new GuildResult { Action = action, Code = code, Name = name });

    // ── 바뀐 길드 알리기 ───────────────────────────────────────

    /// <summary>이 서버에 먼저 반영하고 길드원이 있는 서버에 알린다 (<paramref name="before"/> = 바뀌기 전 길드원 — 빠진 사람의 서버에도).</summary>
    public async Task ChangedAsync(string guildId, long version, WorldGuild? guild, IReadOnlyList<string> left, byte action, IReadOnlyList<WorldGuildMember>? before = null)
    {
        Apply(guildId, version, guild, left, action);
        Changed?.Invoke(guildId, action);
        await PublishAsync(new WorldBusMessage
        {
            Kind = WorldBusMessageKind.GuildChanged, ReplyTo = ServerId, GuildId = guildId, Version = version, Action = action,
            Payload = guild is null ? "" : JsonSerializer.Serialize(guild, Json), Users = left,
        }, (guild?.Members ?? []).Concat(before ?? [])).ConfigureAwait(false);
    }

    /// <summary>이 길드원들 가운데 이 서버에 없는 사람이 있는 서버에 보낸다.</summary>
    public Task PublishAsync(WorldBusMessage message, IEnumerable<WorldGuildMember> members)
        => router.SendAsync(message.GuildId, members.Select(m => m.UserId).Where(u => !Players.Contains(u)).Distinct().ToList(), message);

    /// <summary>이 서버에 길드원이 더 없는 길드 기록을 치운다 (버전은 잠시 뒤에 — <see cref="WorldVersionMap"/>).</summary>
    public void Sweep()
    {
        lock (_gate)
        {
            var local = Players.All.Select(p => p.GuildId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var guildId in _versions.Sweep(local.Contains))
            {
                _guilds.TryRemove(guildId, out _);
                _sends.TryRemove(guildId, out _);
            }
        }
    }

    /// <summary>
    /// 이 서버의 길드원에게 반영한다: 남은 길드원은 길드 연결 · <c>GuildState</c>, 빠진 사람은 빈 <c>GuildState</c> (강퇴면 <c>GuildResult</c> 도).
    /// 서로 다른 서버가 보낸 메시지는 순서가 바뀔 수 있다 — 이미 본 버전 이하는 버린다.
    /// </summary>
    private void Apply(string guildId, long version, WorldGuild? guild, IReadOnlyList<string> left, byte action)
    {
        List<WorldPlayer> recipients = [];
        lock (_gate)
        {
            if (_versions.TryGet(guildId, out var seen) && seen >= version)
            {
                return;
            }

            _versions.Set(guildId, version);
            if (guild is not null)
            {
                foreach (var player in LocalMembers(guild))
                {
                    player.GuildId = guildId;
                    recipients.Add(player);
                }
            }

            if (recipients.Count > 0)
            {
                _guilds[guildId] = guild!;
            }
            else
            {
                _guilds.TryRemove(guildId, out _);
            }

            foreach (var characterId in left)
            {
                if (Players.FindByCharacter(characterId) is { } player && player.GuildId == guildId)
                {
                    player.GuildId = null;
                    Players.Send(player, new GuildState());
                    if (action == GuildActions.Kick && guild is not null)
                    {
                        SendResult(player, GuildActions.Kick, GuildResultCodes.Ok, guild.Name);
                    }
                }
            }
        }

        if (recipients.Count > 0)
        {
            _ = SendStateAsync(guildId, version, recipients);
        }
    }

    /// <summary>
    /// <c>GuildState</c> 를 만들어 보낸다 — 접속 상태(세션 잠금) · 금고(원장)를 읽으므로 뒤에서. 길드마다 하나씩, 그 사이 새 버전이 왔으면 버린다 (새 버전이 다시 보낸다).
    /// </summary>
    private async Task SendStateAsync(string guildId, long version, IReadOnlyList<WorldPlayer> recipients)
    {
        var gate = _sends.GetOrAdd(guildId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_guilds.TryGetValue(guildId, out var guild) || guild.Version != version || !_versions.TryGet(guildId, out var seen) || seen != version)
            {
                return;
            }

            var online = await Task.WhenAll(guild.Members.Select(IsOnlineAsync)).ConfigureAwait(false);
            var bank = await WorldGuildBank.BalanceAsync(persistence, guildId).ConfigureAwait(false);
            var state = new GuildState { GuildId = guildId, Name = guild.Name, Bank = (uint)Math.Clamp(bank, 0, uint.MaxValue) };
            for (var i = 0; i < guild.Members.Count; i++)
            {
                var m = guild.Members[i];
                state.Members.Add(new GuildMemberInfo { Id = m.CharacterId, Name = m.Name, Rank = m.Rank, Online = online[i] });
            }

            foreach (var player in recipients)
            {
                if (player.GuildId == guildId)
                {
                    Players.Send(player, state);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "길드 상태를 보내지 못했다: {Guild}", guildId);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>이 길드원이 월드에 있다 — 이 서버에 있거나, 계정의 세션 잠금이 이 캐릭터 (다른 서버 · 옮기는 중 · 재접속 유예 포함).</summary>
    private async Task<bool> IsOnlineAsync(WorldGuildMember member)
    {
        if (Players.FindByCharacter(member.CharacterId) is not null)
        {
            return true;
        }

        try
        {
            return await sessions.GetAsync(member.UserId).ConfigureAwait(false) is { } lease && lease.CharacterId == member.CharacterId;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "길드원 접속 확인 실패: {Character}", member.CharacterId);
            return false;
        }
    }

    /// <summary>입장 · 다른 서버에서 옮겨 옴 · 재접속: 저장소에서 길드를 찾아 붙이고 <c>GuildState</c> 를, 처음 들어왔으면 다른 길드원에게 접속을 알린다.</summary>
    public async Task LoadAsync(WorldPlayer player, bool announce)
    {
        if (player.Character is null)
        {
            return;
        }

        try
        {
            if (await store.FindAsync(player.CharacterId).ConfigureAwait(false) is not { } guildId
                || await store.GetAsync(guildId).ConfigureAwait(false) is not { } guild
                || guild.Member(player.CharacterId) is null)
            {
                return;
            }

            long version;
            lock (_gate)
            {
                if (!Players.TryGet(player.UserId, out var current) || current != player)
                {
                    return;
                }

                version = guild.Version;
                if (!_versions.TryGet(guildId, out var seen) || seen <= version)
                {
                    _versions.Set(guildId, version);
                    _guilds[guildId] = guild;
                }
                else if (_guilds.TryGetValue(guildId, out var latest) && latest.Member(player.CharacterId) is not null)
                {
                    version = seen;
                }
                else
                {
                    return; // 읽는 사이 해산했거나 빠졌다
                }

                player.GuildId = guildId;
            }

            await SendStateAsync(guildId, version, [player]).ConfigureAwait(false);
            if (announce)
            {
                await PresenceAsync(player, guildId, online: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "길드를 읽지 못했다: {Character}", player.CharacterId);
        }
    }

    /// <summary>접속 · 로그아웃을 이 서버와 다른 서버의 길드원에게.</summary>
    public async Task PresenceAsync(WorldPlayer player, string guildId, bool online)
    {
        DeliverPresence(guildId, player.CharacterId, online);
        if ((_guilds.TryGetValue(guildId, out var known) ? known : await store.GetAsync(guildId).ConfigureAwait(false)) is { } guild)
        {
            await PublishAsync(new WorldBusMessage { Kind = WorldBusMessageKind.GuildPresence, ReplyTo = ServerId, GuildId = guildId, Payload = player.CharacterId, Code = online ? (byte)1 : (byte)0 }, guild.Members).ConfigureAwait(false);
        }
    }

    private void DeliverPresence(string guildId, string characterId, bool online)
    {
        if (!_guilds.TryGetValue(guildId, out var guild))
        {
            return;
        }

        var message = new GuildPresence { Id = characterId, Online = online };
        foreach (var player in LocalMembers(guild))
        {
            if (player.CharacterId != characterId)
            {
                Players.Send(player, message);
            }
        }
    }

    // ── 길드 채팅 ─────────────────────────────────────────────

    /// <summary>길드 채팅 (필터를 거친 뒤): 이 서버의 길드원에게 바로, 다른 서버에 길드원이 있으면 백플레인으로. 길드가 없으면 false.</summary>
    public bool Chat(long sessionId, string speaker, string text)
    {
        if (!Players.TryGetBySession(sessionId, out var player) || player.GuildId is not { } guildId || !_guilds.TryGetValue(guildId, out var guild))
        {
            return false;
        }

        DeliverChat(guild, speaker, text);
        _ = PublishAsync(new WorldBusMessage { Kind = WorldBusMessageKind.GuildChat, ReplyTo = ServerId, GuildId = guildId, From = speaker, Text = text }, guild.Members);
        return true;
    }

    private void DeliverChat(WorldGuild guild, string speaker, string text)
    {
        foreach (var player in LocalMembers(guild))
        {
            if (player.DetachedUntil is null)
            {
                Neo.World.Chat.WorldChat.Deliver(player.Session, ChatChannels.Guild, 0, speaker, "", text);
            }
        }
    }

    public void DeliverBank(string guildId, long balance, string by, long delta)
    {
        if (!_guilds.TryGetValue(guildId, out var guild))
        {
            return;
        }

        var message = new GuildBank { Gold = (uint)Math.Clamp(balance, 0, uint.MaxValue), By = by, Delta = (int)Math.Clamp(delta, int.MinValue, int.MaxValue) };
        foreach (var player in LocalMembers(guild))
        {
            Players.Send(player, message);
        }
    }

    // ── 백플레인 ──────────────────────────────────────────────

    private void OnBusMessage(WorldBusMessage message)
    {
        if (message.ReplyTo == ServerId)
        {
            return; // 보낸 서버는 이미 자기 쪽에 반영했다
        }

        switch (message.Kind)
        {
            case WorldBusMessageKind.GuildChanged:
                var guild = message.Payload.Length == 0 ? null : JsonSerializer.Deserialize<WorldGuild>(message.Payload, Json);
                Apply(message.GuildId, message.Version, guild, message.Users ?? [], message.Action);
                break;

            case WorldBusMessageKind.GuildChat:
                if (_guilds.TryGetValue(message.GuildId, out var chatGuild))
                {
                    DeliverChat(chatGuild, message.From, message.Text);
                }

                break;

            case WorldBusMessageKind.GuildPresence:
                DeliverPresence(message.GuildId, message.Payload, message.Code == 1);
                break;

            case WorldBusMessageKind.GuildBank:
                DeliverBank(message.GuildId, message.Amount, message.From, message.Delta);
                break;
        }
    }

    /// <summary>이 서버에 있는 그 길드의 길드원.</summary>
    private IEnumerable<WorldPlayer> LocalMembers(WorldGuild guild)
    {
        foreach (var member in guild.Members)
        {
            if (Players.TryGet(member.UserId, out var player) && player.CharacterId == member.CharacterId)
            {
                yield return player;
            }
        }
    }
}
