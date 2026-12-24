using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Neo.World.Characters;
using Neo.World.Chat;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Trade;
using Neo.World.Zones;
using static Neo.World.Entry.WorldWire;

namespace Neo.World.Mail;

/// <summary>
/// 우편 (M10, docs/MMORPG_SERVER_DESIGN.md §10). 우편 행은 DB, 첨부는 원장(소유자 <c>mail:{받는 캐릭터}</c>) — 존 서버는 들고 있지 않는다.
/// <list type="bullet">
/// <item>보내기: 이름으로 (접속하지 않은 캐릭터도), 첨부 + 우편값을 원장 작업 하나로 옮긴다</item>
/// <item>받기: 첨부를 모두 한 번에, 서버 여러 대에서 동시에 해도 한 번만 (우편 행의 버전)</item>
/// <item>우편 · 경매 요청은 캐릭터마다 온 순서대로 하나씩, <see cref="WorldMarketQueue.MaxPending"/> 개까지 기다린다 (넘으면 Busy)</item>
/// <item>새 우편은 받는 캐릭터가 어느 존 서버에 있든 <c>MailArrived</c> 로 알린다 — 알림을 놓쳐도 다음 입장의 <c>MailCatalog</c> 에 읽지 않은 수가 있다</item>
/// </list>
/// </summary>
public sealed class WorldMailFeature(
    WorldFeatureContext context, WorldInventory inventory, WorldTradeFeature trade, IWorldBus bus, ILogger<WorldMailFeature> logger, IWorldMailService? mail = null, IChatFilter? chatFilter = null)
    : WorldFeature(context, logger)
{
    private readonly IWorldMailService? _mail = mail;
    private readonly IChatFilter? _chatFilter = chatFilter;
    private readonly IWorldBus _bus = bus;
    private readonly WorldInventory _inventory = inventory;
    private readonly WorldTradeFeature _trade = trade;

    private WorldMailOptions MailOptions => Options.Mail;

    internal bool Enabled => Persistence is not null && _mail is not null && MailOptions.Enabled;

    /// <summary>우편 요청이 끝났다 (캐릭터, 동작 <see cref="MailActions"/>, 코드 <see cref="MailResultCodes"/>, 걸린 시간 ms). 통계 · 로그용.</summary>
    public event Action<string, byte, byte, double>? Handled;

    protected internal override void Register(WorldFeatureRegistry registry)
    {
        registry.On<MailListRequest>((player, _) => Run(player, MailActions.List, "", ListMailAsync));
        registry.On<MailOpen>((player, message) => Run(player, MailActions.Open, message.MailId, p => OpenMailAsync(p, message.MailId)));
        registry.On<MailSend>((player, message) => Run(player, MailActions.Send, "", p => SendMailAsync(p, message)));
        registry.On<MailClaim>((player, message) => Run(player, MailActions.Claim, message.MailId, p => ClaimMailAsync(p, message.MailId)));
        registry.On<MailDelete>((player, message) => Run(player, MailActions.Delete, message.MailId,
            async p => new MailReply(await _mail!.DeleteAsync(p.CharacterId, message.MailId).ConfigureAwait(false), message.MailId)));
        registry.OnBus(WorldBusMessageKind.MailArrived, OnMailArrivedAsync, background: true);
    }

    /// <summary>
    /// 시스템 우편 (이벤트 보상 · 보전 — 게임 코드가 부른다). 첨부는 새로 만들어 낸다. 같은 <paramref name="mailId"/> 로 다시 불러도 한 통.
    /// 받는 캐릭터가 어느 존 서버에 있든 알린다.
    /// </summary>
    public async Task<byte> SendSystemMailAsync(string characterId, string characterName, string subject, string body, WorldAssets assets, Guid mailId, CancellationToken cancellationToken = default)
    {
        if (!Enabled)
        {
            return MailResultCodes.Unavailable;
        }

        var code = await _mail!.SendSystemAsync(characterId, characterName, subject, body, assets, mailId, cancellationToken).ConfigureAwait(false);
        if (code == MailResultCodes.Ok)
        {
            await NotifyAsync([characterId]).ConfigureAwait(false);
        }

        return code;
    }

    private readonly record struct MailReply(byte Code, string MailId = "", ushort ItemId = 0, bool Silent = false);

    private void Run(WorldPlayer player, byte action, string mailId, Func<WorldPlayer, Task<MailReply>> work)
    {
        if (!Enabled || player.Character is null)
        {
            Reply(new MailReply(MailResultCodes.Unavailable, mailId));
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var accepted = player.State<WorldMarketQueue>().TryRun(async () =>
        {
            var reply = new MailReply(MailResultCodes.Busy, mailId);
            try
            {
                reply = await Players.IsNearAnyAsync(player, MailOptions.Npcs, MailOptions.Range).ConfigureAwait(false)
                    ? await work(player).ConfigureAwait(false)
                    : new MailReply(MailResultCodes.TooFar, mailId);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "우편 요청 실패: {Character} 동작 {Action}", player.CharacterId, action);
            }

            if (!reply.Silent)
            {
                Reply(reply);
            }

            Handled?.Invoke(player.CharacterId, action, reply.Code, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        });
        if (!accepted)
        {
            Reply(new MailReply(MailResultCodes.Busy, mailId));
        }

        void Reply(MailReply reply) => Players.Send(player, new MailResult { Action = action, Code = reply.Code, MailId = reply.MailId, ItemId = reply.ItemId });
    }

    private async Task<MailReply> ListMailAsync(WorldPlayer player)
    {
        var box = await _mail!.ListAsync(player.CharacterId, MailOptions.ListSize).ConfigureAwait(false);
        var now = Time.GetUtcNow().UtcDateTime;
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

        Players.Send(player, list);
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

        Players.Send(player, new MailContent { MailId = mailId, Body = mail.Body });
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

        if (_trade.IsTrading(player))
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
        var (recipientId, recipientUser, recipientName) = Players.FindByName(name) is { Character: not null } local
            ? (local.CharacterId, local.UserId, local.ChatName)
            : name.Length > 0 && await Persistence!.Store.FindByNameAsync(name).ConfigureAwait(false) is { } record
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
        if (_inventory.Owns(player, spent, items) is var owns && owns != TradeResultCodes.Ok)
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
        var now = Time.GetUtcNow();
        var sends = player.State<SendTimes>().Recent;
        while (sends.TryPeek(out var first) && now - first >= TimeSpan.FromMinutes(1))
        {
            sends.Dequeue();
        }

        if (sends.Count >= MailOptions.SendsPerMinute)
        {
            return new MailReply(MailResultCodes.RateLimited);
        }

        if (spent > 0 && !await Persistence!.Economy.FlushGoldAsync(player.CharacterId).ConfigureAwait(false))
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

        sends.Enqueue(now);
        _inventory.ChangeBag(player, -spent, assets.Items, -1);
        await NotifyAsync([recipientId]).ConfigureAwait(false);
        return new MailReply(MailResultCodes.Ok, id.ToString("N"));
    }

    private async Task<MailReply> ClaimMailAsync(WorldPlayer player, string mailId)
    {
        if (!_inventory.BagLoaded(player))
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

        if (!_inventory.HasRoom(player, incoming, []))
        {
            return new MailReply(MailResultCodes.BagFull, mailId);
        }

        var (result, assets) = await _mail.ClaimAsync(player.CharacterId, mailId).ConfigureAwait(false);
        if (result == MailResultCodes.Ok)
        {
            _inventory.ChangeBag(player, assets.Gold, assets.Items, 1);
        }

        return new MailReply(result, mailId);
    }

    // ── 새 우편 알림 ──────────────────────────────────────────

    /// <summary>새 우편을 받은 캐릭터들에게 알린다 — 이 서버에 있으면 바로, 아니면 모든 서버에. 실패해도 우편은 남아 있다.</summary>
    internal async Task NotifyAsync(IEnumerable<string> characterIds)
    {
        foreach (var characterId in characterIds)
        {
            try
            {
                if (Players.FindByCharacter(characterId) is { } player)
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
                Logger.LogWarning(ex, "새 우편 알림 실패: {Character}", characterId);
            }
        }
    }

    private async Task OnMailArrivedAsync(WorldBusMessage message)
    {
        if (Enabled && message.ReplyTo != ServerId && Players.FindByCharacter(message.Payload) is { } player)
        {
            await SendMailArrivedAsync(player).ConfigureAwait(false);
        }
    }

    private async Task SendMailArrivedAsync(WorldPlayer player)
    {
        var unread = await _mail!.CountUnreadAsync(player.CharacterId).ConfigureAwait(false);
        Players.Send(player, new MailArrived { Unread = (ushort)Math.Min(unread, ushort.MaxValue) });
    }

    /// <summary>입장 · 재접속 뒤: 우편함 · 읽지 않은 수.</summary>
    protected internal override async Task OnReadyAsync(WorldPlayer player)
    {
        if (!Enabled || player.Character is null)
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
            Logger.LogWarning(ex, "읽지 않은 우편 수를 못 읽었다: {Character}", player.CharacterId);
        }

        var catalog = new MailCatalog { Postage = (uint)MailOptions.Postage, MaxItems = (byte)MailOptions.MaxItems, Unread = (ushort)Math.Min(unread, ushort.MaxValue) };
        catalog.Npcs.AddRange(MailOptions.Npcs.Select(Players.NpcInfo));
        Players.Send(player, catalog);
    }

    /// <summary>만료된 우편을 지우거나 돌려보낸다 (서버마다 돌지만 한 통은 한 번만 — 우편 행의 버전).</summary>
    protected internal override async Task RunAsync(CancellationToken stopping)
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await Task.Delay(MailOptions.SweepInterval, Time, stopping).ConfigureAwait(false);
                try
                {
                    await NotifyAsync(await _mail!.SweepAsync(cancellationToken: stopping).ConfigureAwait(false)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Logger.LogWarning(ex, "우편 만료 처리 실패 — 다음에 다시");
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    /// <summary>최근 1분에 보낸 우편의 시각 (요청 줄 안에서만 쓴다).</summary>
    private sealed class SendTimes
    {
        public Queue<DateTimeOffset> Recent { get; } = new();
    }
}
