using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Neo.World.Characters;
using Neo.World.Chat;
using Neo.World.Mail;
using Neo.World.Protocol;
using Neo.World.Storage;
using Neo.World.Trade;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 우편 (M10, docs/MMORPG_SERVER_DESIGN.md §10). 우편 행은 DB, 첨부는 원장(소유자 <c>mail:{받는 캐릭터}</c>) — 존 서버는 들고 있지 않는다.
/// <list type="bullet">
/// <item>보내기: 이름으로 (접속하지 않은 캐릭터도), 첨부 + 우편값을 원장 작업 하나로 옮긴다</item>
/// <item>받기: 첨부를 모두 한 번에, 서버 여러 대에서 동시에 해도 한 번만 (우편 행의 버전)</item>
/// <item>우편 · 경매 요청은 캐릭터마다 온 순서대로 하나씩, <see cref="MaxMarketPending"/> 개까지 기다린다 (넘으면 Busy)</item>
/// <item>새 우편은 받는 캐릭터가 어느 존 서버에 있든 <c>MailArrived</c> 로 알린다 — 알림을 놓쳐도 다음 입장의 <c>MailCatalog</c> 에 읽지 않은 수가 있다</item>
/// </list>
/// </summary>
public sealed partial class WorldEntryHost
{
    private const int MaxMarketPending = 16;
    private readonly IWorldMailService? _mail;
    private readonly IChatFilter? _chatFilter;
    private Task? _mailLoop;

    private WorldMailOptions MailOptions => _world.Mail;

    private bool MailEnabled => _persistence is not null && _mail is not null && MailOptions.Enabled;

    /// <summary>우편 요청이 끝났다 (캐릭터, 동작 <see cref="MailActions"/>, 코드 <see cref="MailResultCodes"/>, 걸린 시간 ms). 통계 · 로그용.</summary>
    public event Action<string, byte, byte, double>? MailHandled;

    internal void OnMailList(IWorldSession session) => RunMail(session, MailActions.List, "", player => ListMailAsync(player));

    internal void OnMailOpen(IWorldSession session, string mailId) => RunMail(session, MailActions.Open, mailId, player => OpenMailAsync(player, mailId));

    internal void OnMailSend(IWorldSession session, MailSend send) => RunMail(session, MailActions.Send, "", player => SendMailAsync(player, send));

    internal void OnMailClaim(IWorldSession session, string mailId) => RunMail(session, MailActions.Claim, mailId, player => ClaimMailAsync(player, mailId));

    internal void OnMailDelete(IWorldSession session, string mailId)
        => RunMail(session, MailActions.Delete, mailId, async player => new MailReply(await _mail!.DeleteAsync(player.CharacterId, mailId).ConfigureAwait(false), mailId));

    /// <summary>
    /// 시스템 우편 (이벤트 보상 · 보전 — 게임 코드가 부른다). 첨부는 새로 만들어 낸다. 같은 <paramref name="mailId"/> 로 다시 불러도 한 통.
    /// 받는 캐릭터가 어느 존 서버에 있든 알린다.
    /// </summary>
    public async Task<byte> SendSystemMailAsync(string characterId, string characterName, string subject, string body, WorldAssets assets, Guid mailId, CancellationToken cancellationToken = default)
    {
        if (!MailEnabled)
        {
            return MailResultCodes.Unavailable;
        }

        var code = await _mail!.SendSystemAsync(characterId, characterName, subject, body, assets, mailId, cancellationToken).ConfigureAwait(false);
        if (code == MailResultCodes.Ok)
        {
            await NotifyMailAsync([characterId]).ConfigureAwait(false);
        }

        return code;
    }

    private readonly record struct MailReply(byte Code, string MailId = "", ushort ItemId = 0, bool Silent = false);

    private void RunMail(IWorldSession session, byte action, string mailId, Func<WorldPlayer, Task<MailReply>> work)
    {
        if (!_bySession.TryGetValue(session.Id, out var player))
        {
            return;
        }

        if (!MailEnabled || player.Character is null)
        {
            Reply(new MailReply(MailResultCodes.Unavailable, mailId));
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var accepted = RunMarket(player, async () =>
        {
            var reply = new MailReply(MailResultCodes.Busy, mailId);
            try
            {
                reply = await NearAsync(player, MailOptions.Npcs, MailOptions.Range).ConfigureAwait(false)
                    ? await work(player).ConfigureAwait(false)
                    : new MailReply(MailResultCodes.TooFar, mailId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "우편 요청 실패: {Character} 동작 {Action}", player.CharacterId, action);
            }

            if (!reply.Silent)
            {
                Reply(reply);
            }

            MailHandled?.Invoke(player.CharacterId, action, reply.Code, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        });
        if (!accepted)
        {
            Reply(new MailReply(MailResultCodes.Busy, mailId));
        }

        void Reply(MailReply reply) => SendToPlayer(player, new MailResult { Action = action, Code = reply.Code, MailId = reply.MailId, ItemId = reply.ItemId });
    }

    private async Task<MailReply> ListMailAsync(WorldPlayer player)
    {
        var box = await _mail!.ListAsync(player.CharacterId, MailOptions.ListSize).ConfigureAwait(false);
        var now = _time.GetUtcNow().UtcDateTime;
        var list = new MailList { Total = (ushort)Math.Min(box.Total, ushort.MaxValue), Unread = (ushort)Math.Min(box.Unread, ushort.MaxValue) };
        foreach (var mail in box.Mails)
        {
            var index = (byte)list.Mails.Count;
            list.Mails.Add(new MailInfo
            {
                Id = mail.MailId,
                Kind = mail.Kind,
                FromName = mail.FromName,
                Subject = mail.Subject,
                Gold = ToUInt(mail.Assets.Gold),
                Claimable = mail.Claimable,
                Opened = mail.Read,
                AgeSeconds = ToSeconds(now - mail.CreatedAtUtc),
                ExpiresInSeconds = mail.ExpiresAtUtc is { } expires ? Math.Max(1, ToSeconds(expires - now)) : 0,
                AboutItemId = mail.AboutCode.Length > 0 ? Combat.FindItem(mail.AboutCode)?.Id ?? 0 : (ushort)0,
                AboutCount = ToUInt(mail.AboutCount),
            });
            foreach (var (code, count) in mail.Assets.Items)
            {
                if (Combat.FindItem(code) is { } item)
                {
                    list.Items.Add(new MailItem { Mail = index, ItemId = item.Id, Count = ToUInt(count) });
                }
            }
        }

        SendToPlayer(player, list);
        return new MailReply(MailResultCodes.Ok, Silent: true);
    }

    private async Task<MailReply> OpenMailAsync(WorldPlayer player, string mailId)
    {
        if (await _mail!.GetAsync(player.CharacterId, mailId).ConfigureAwait(false) is not { } mail)
        {
            return new MailReply(MailResultCodes.NotFound, mailId);
        }

        if (!mail.Read)
        {
            await _mail.MarkReadAsync(player.CharacterId, mailId).ConfigureAwait(false);
        }

        SendToPlayer(player, new MailContent { MailId = mailId, Body = mail.Body });
        return new MailReply(MailResultCodes.Ok, mailId, Silent: true);
    }

    private async Task<MailReply> SendMailAsync(WorldPlayer player, MailSend send)
    {
        var (subject, body, name) = (send.Subject.Trim(), send.Body.Trim().ReplaceLineEndings("\n"), send.To.Trim());
        if (subject.Length == 0 || subject.Length > MailOptions.SubjectMaxLength || body.Length > MailOptions.BodyMaxLength
            || subject.Any(char.IsControl) || body.Any(c => char.IsControl(c) && c != '\n'))
        {
            return new MailReply(MailResultCodes.InvalidText);
        }

        if (player.Trade is not null)
        {
            return new MailReply(MailResultCodes.InTrade);
        }

        var items = new List<(ItemDefinition Item, long Count)>();
        foreach (var stack in send.Items)
        {
            if (Combat.FindItem(stack.ItemId) is not { } item)
            {
                return new MailReply(MailResultCodes.NotFound, ItemId: stack.ItemId);
            }

            if (stack.Count == 0 || items.Count >= MailOptions.MaxItems || items.Exists(i => i.Item.Id == item.Id))
            {
                return new MailReply(MailResultCodes.InvalidAmount, ItemId: stack.ItemId);
            }

            items.Add((item, stack.Count));
        }

        // 받는 사람: 이 서버에 있으면 바로, 아니면 캐릭터 저장소에서 (접속하지 않았거나 다른 서버)
        var (recipientId, recipientUser, recipientName) = FindLocal(name) is { Character: not null } local
            ? (local.CharacterId, local.UserId, local.ChatName)
            : name.Length > 0 && await _persistence!.Store.FindByNameAsync(name).ConfigureAwait(false) is { } record
                ? (record.CharacterId, record.UserId, record.Name)
                : ("", "", "");
        if (recipientId.Length == 0)
        {
            return new MailReply(MailResultCodes.RecipientNotFound);
        }

        if (recipientId == player.CharacterId)
        {
            return new MailReply(MailResultCodes.Self);
        }

        // 거래할 수 있는 것만 — 계정 귀속은 같은 계정의 캐릭터에게는 된다 (계정 창고와 같다)
        if (items.Find(i => !i.Item.CanTrade && !(i.Item.Bind == ItemBinds.Account && recipientUser == player.UserId)).Item is { } refused)
        {
            return new MailReply(MailResultCodes.NotSendable, ItemId: refused.Id);
        }

        var spent = (long)send.Gold + MailOptions.Postage;
        if (Owns(player, spent, items) is var owns && owns != TradeResultCodes.Ok)
        {
            return new MailReply(owns == TradeResultCodes.Loading ? MailResultCodes.Loading : MailResultCodes.NotOwned);
        }

        if (_chatFilter is not null)
        {
            var filteredSubject = _chatFilter.Filter(new ChatFilterContext(player.Session, ChatChannels.Mail, player.ChatName, recipientName, subject));
            var filteredBody = body.Length == 0 ? body : _chatFilter.Filter(new ChatFilterContext(player.Session, ChatChannels.Mail, player.ChatName, recipientName, body));
            if (filteredSubject is null || filteredBody is null)
            {
                return new MailReply(MailResultCodes.Blocked);
            }

            // 가린 글이 길어져도 저장할 수 있는 길이로
            subject = filteredSubject.Length > MailOptions.SubjectMaxLength ? filteredSubject[..MailOptions.SubjectMaxLength] : filteredSubject;
            body = filteredBody.Length > MailOptions.BodyMaxLength ? filteredBody[..MailOptions.BodyMaxLength] : filteredBody;
        }

        // 1분에 몇 통까지 (이 캐릭터의 우편 요청은 하나씩 처리되므로 잠그지 않는다)
        var now = _time.GetUtcNow();
        while (player.MailSends.TryPeek(out var first) && now - first >= TimeSpan.FromMinutes(1))
        {
            player.MailSends.Dequeue();
        }

        if (player.MailSends.Count >= MailOptions.SendsPerMinute)
        {
            return new MailReply(MailResultCodes.RateLimited);
        }

        if (spent > 0 && !await _persistence!.Economy.FlushGoldAsync(player.CharacterId).ConfigureAwait(false))
        {
            return new MailReply(MailResultCodes.Busy);
        }

        var id = Guid.NewGuid();
        var assets = new WorldAssets(send.Gold, items.ToDictionary(i => i.Item.ResolvedCode, i => i.Count, StringComparer.Ordinal));
        var code = await _mail!.SendAsync(new WorldMailDraft(player.CharacterId, player.ChatName, recipientId, recipientName, subject, body, assets), id).ConfigureAwait(false);
        if (code != MailResultCodes.Ok)
        {
            return new MailReply(code);
        }

        player.MailSends.Enqueue(now);
        ChangeBag(player, -spent, assets.Items, -1);
        await NotifyMailAsync([recipientId]).ConfigureAwait(false);
        return new MailReply(MailResultCodes.Ok, id.ToString("N"));
    }

    private async Task<MailReply> ClaimMailAsync(WorldPlayer player, string mailId)
    {
        if (!BagLoaded(player))
        {
            return new MailReply(MailResultCodes.Loading, mailId);
        }

        if (await _mail!.GetAsync(player.CharacterId, mailId).ConfigureAwait(false) is not { } mail)
        {
            return new MailReply(MailResultCodes.NotFound, mailId);
        }

        if (!mail.Claimable)
        {
            return new MailReply(MailResultCodes.NothingToClaim, mailId);
        }

        var incoming = new List<(ItemDefinition Item, long Count)>();
        foreach (var (code, count) in mail.Assets.Items)
        {
            if (Combat.FindItem(code) is { } item)
            {
                incoming.Add((item, count));
            }
        }

        if (!HasRoom(player, incoming, []))
        {
            return new MailReply(MailResultCodes.BagFull, mailId);
        }

        var (result, assets) = await _mail.ClaimAsync(player.CharacterId, mailId).ConfigureAwait(false);
        if (result == MailResultCodes.Ok)
        {
            ChangeBag(player, assets.Gold, assets.Items, 1);
        }

        return new MailReply(result, mailId);
    }

    // ── 새 우편 알림 ──────────────────────────────────────────

    /// <summary>새 우편을 받은 캐릭터들에게 알린다 — 이 서버에 있으면 바로, 아니면 모든 서버에. 실패해도 우편은 남아 있다.</summary>
    private async Task NotifyMailAsync(IEnumerable<string> characterIds)
    {
        foreach (var characterId in characterIds)
        {
            try
            {
                if (LocalCharacter(characterId) is { } player)
                {
                    await SendMailArrivedAsync(player).ConfigureAwait(false);
                }
                else
                {
                    await _bus.PublishAsync(null, new WorldBusMessage { Kind = WorldBusMessageKind.MailArrived, ReplyTo = ServerId, Payload = characterId }).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "새 우편 알림 실패: {Character}", characterId);
            }
        }
    }

    private async Task OnMailArrivedAsync(WorldBusMessage message)
    {
        if (MailEnabled && message.ReplyTo != ServerId && LocalCharacter(message.Payload) is { } player)
        {
            await SendMailArrivedAsync(player).ConfigureAwait(false);
        }
    }

    private async Task SendMailArrivedAsync(WorldPlayer player)
    {
        var unread = await _mail!.CountUnreadAsync(player.CharacterId).ConfigureAwait(false);
        SendToPlayer(player, new MailArrived { Unread = (ushort)Math.Min(unread, ushort.MaxValue) });
    }

    /// <summary>입장 · 재접속 뒤: 우편함 · 읽지 않은 수, 경매장.</summary>
    private async Task SendMarketCatalogsAsync(WorldPlayer player)
    {
        if (AuctionEnabled)
        {
            SendToPlayer(player, AuctionCatalogMessage());
        }

        if (!MailEnabled || player.Character is null)
        {
            return;
        }

        var unread = 0;
        try
        {
            unread = await _mail!.CountUnreadAsync(player.CharacterId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "읽지 않은 우편 수를 못 읽었다: {Character}", player.CharacterId);
        }

        var catalog = new MailCatalog { Postage = (uint)MailOptions.Postage, MaxItems = (byte)MailOptions.MaxItems, Unread = (ushort)Math.Min(unread, ushort.MaxValue) };
        catalog.Npcs.AddRange(MailOptions.Npcs.Select(NpcInfo));
        SendToPlayer(player, catalog);
    }

    /// <summary>만료된 우편을 지우거나 돌려보낸다 (서버마다 돌지만 한 통은 한 번만 — 우편 행의 버전).</summary>
    private async Task MailLoopAsync(CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await Task.Delay(MailOptions.SweepInterval, _time, stopping).ConfigureAwait(false);
                try
                {
                    await NotifyMailAsync(await _mail!.SweepAsync(cancellationToken: stopping).ConfigureAwait(false)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "우편 만료 처리 실패 — 다음에 다시");
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    // ── 우편 · 경매 공통 ──────────────────────────────────────

    /// <summary>이 캐릭터의 우편 · 경매 요청을 온 순서대로 하나씩 한다. 너무 밀렸으면 false.</summary>
    private static bool RunMarket(WorldPlayer player, Func<Task> work)
    {
        if (Interlocked.Increment(ref player.MarketPending) > MaxMarketPending)
        {
            Interlocked.Decrement(ref player.MarketPending);
            return false;
        }

        Task previous;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (player.MarketGate)
        {
            (previous, player.MarketTail) = (player.MarketTail, done.Task);
        }

        _ = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false); // 언제나 성공으로 끝난다
            try
            {
                await work().ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref player.MarketPending);
                done.SetResult();
            }
        });
        return true;
    }

    /// <summary>이 자리들 가운데 하나의 근처다. 자리가 없으면 어디서나 된다.</summary>
    private async Task<bool> NearAsync(WorldPlayer player, List<StorageNpcDefinition> npcs, float range)
    {
        if (npcs.Count == 0)
        {
            return true;
        }

        return await PositionOrNullAsync(player.Session.Id).ConfigureAwait(false) is { } at
            && npcs.Exists(n => n.MapId == at.Zone.MapId && (at.X - n.X) * (at.X - n.X) + (at.Z - n.Z) * (at.Z - n.Z) <= range * range);
    }

    /// <summary>
    /// 원장에 반영된 변화를 이 서버의 가방에도: 골드 <paramref name="gold"/>(음수면 나감), 아이템은 <paramref name="sign"/> × 개수.
    /// 나가서 없어진 장비는 빼고(거래와 같다), 능력치 · 가방 · 모으기 퀘스트를 다시 보낸다.
    /// </summary>
    private void ChangeBag(WorldPlayer player, long gold, IReadOnlyDictionary<string, long> items, int sign)
    {
        lock (player)
        {
            player.WalletGold += gold;
            if (player.Items is { } bag)
            {
                foreach (var (code, count) in items)
                {
                    bag[code] = bag.GetValueOrDefault(code) + sign * count;
                }
            }
        }

        if (sign < 0 && items.Count > 0)
        {
            player.Character?.Update(c =>
            {
                foreach (var (slot, equipped) in c.Progress.Equipped.ToArray())
                {
                    if (items.ContainsKey(equipped) && Owned(player, equipped) <= 0)
                    {
                        c.Progress.Equipped.Remove(slot);
                    }
                }
            });
        }

        if (items.Count > 0)
        {
            ApplyStats(player);
        }

        SendInventory(player);
        if (items.Count > 0)
        {
            RefreshCollectQuests(player);
        }
    }

    private static QuestNpcInfo NpcInfo(StorageNpcDefinition npc)
        => new() { Id = npc.Id, Name = npc.Name, MapId = npc.MapId, X = (ushort)Math.Clamp(npc.X, 0, ushort.MaxValue), Z = (ushort)Math.Clamp(npc.Z, 0, ushort.MaxValue) };

    private static uint ToUInt(long value) => (uint)Math.Clamp(value, 0, uint.MaxValue);

    private static uint ToSeconds(TimeSpan time) => (uint)Math.Clamp(Math.Ceiling(time.TotalSeconds), 0, uint.MaxValue);
}
