using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Neo.Client.World;
using Neo.Client;
using Neo.Client.Godot;

namespace NeoWander;

/// <summary>
/// 헤드리스 검증 시나리오 — 실제 서버에 새 게스트 둘(A · B)로 붙어 아래를 확인하고 <c>[PASS]</c>/<c>[FAIL]</c> 을 찍는다. 종료 코드 0 = 모두 통과.
/// <c>godot --headless --path samples/World/godot -- --scenario --server=http://localhost:5090</c> (README).
/// </summary>
public sealed class Scenario
{
    private readonly Uri _server;
    private readonly QueueDispatcher _queue;
    private readonly bool _webSocket;
    private readonly string? _tlsPin;
    private readonly int _mainThread = System.Environment.CurrentManagedThreadId;
    private int _passed;
    private int _failed;

    public Scenario(Uri server, QueueDispatcher queue, bool webSocket, string? tlsPin = null)
    {
        _server = server;
        _queue = queue;
        _webSocket = webSocket;
        _tlsPin = tlsPin;
    }

    public async Task<int> RunAsync()
    {
        var run = Guid.NewGuid().ToString("N")[..6];
        GD.Print($"Neo Wander 시나리오 — {_server} ({(_webSocket ? "WebSocket" : "TCP")})");
        try
        {
            await RunCoreAsync(run);
        }
        catch (Exception ex)
        {
            Check("예외 없이 끝남", false, ex.ToString());
        }

        GD.Print($"[RESULT] {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private async Task RunCoreAsync(string run)
    {
        using var a = new WanderSession(_server, _queue, "scenario-a-" + run, webSocket: _webSocket, tlsPin: _tlsPin);
        using var b = new WanderSession(_server, _queue, "scenario-b-" + run, webSocket: _webSocket, tlsPin: _tlsPin);

        // 1) 로그인 · 캐릭터
        Check("A 게스트 로그인", (await a.SignInAsync()).IsSuccess);
        Check("B 게스트 로그인", (await b.SignInAsync()).IsSuccess);
        Check("새 계정은 캐릭터가 없다", (await a.CharactersAsync()).Count == 0);
        var created = await a.CreateAsync("Ash" + run);
        Check("A 캐릭터 만들기", created.IsSuccess, created.Error?.Message);
        var taken = await b.CreateAsync("Ash" + run);
        Check("같은 이름은 거절 (name_taken)", taken.IsFailure && taken.Error!.Code == WorldErrorCodes.NameTaken, taken.Error?.Code);
        var bad = await b.CreateAsync("x");
        Check("짧은 이름은 거절 (검증)", bad.IsFailure);
        var createdB = await b.CreateAsync("Birch" + run);
        Check("B 캐릭터 만들기", createdB.IsSuccess, createdB.Error?.Message);
        var listed = await a.CharactersAsync();
        Check("A 캐릭터 목록", listed.Count == 1 && listed[0].Name == "Ash" + run && listed[0].MapId == 1);

        // 2) 입장
        var enteredA = await a.EnterAsync(listed[0]);
        Check("A 입장 (티켓 → 존 서버)", enteredA.IsSuccess, enteredA.Error?.Message);
        var enteredB = await b.EnterAsync((await b.CharactersAsync())[0]);
        Check("B 입장", enteredB.IsSuccess, enteredB.Error?.Message);
        if (a.Connection is null || b.Connection is null) return;
        var ca = a.Connection;
        var cb = b.Connection;
        var mainThread = true;
        ca.On<Neo.World.Protocol.AoiUpdate>(_ => mainThread &= System.Environment.CurrentManagedThreadId == _mainThread);
        Check("맵 1 (초원) 에 들어옴", ca.Zone?.MapId == 1 && cb.Zone?.MapId == 1);
        Check("내 엔터티 번호를 받음", ca.EntityId != 0 && cb.EntityId != 0);

        // 3) 서로 보기 · NPC · 골드
        Check("A 가 B 를 본다", await WaitAsync(() => ca.Entities.TryGet(cb.EntityId, out _), 5));

        // 3.5) 채팅 — 주변 채팅은 시야 안의 B 에게, 샘플 필터가 가린다
        var chatB = new System.Collections.Generic.List<Neo.World.Protocol.ChatMessage>();
        var chatA = new System.Collections.Generic.List<Neo.World.Protocol.ChatMessage>();
        cb.ChatReceived += chatB.Add;
        ca.ChatReceived += chatA.Add;
        ca.Say("안녕 바보야");
        Check("주변 채팅이 B 에게 (필터가 가림)", await WaitAsync(() => chatB.Any(m => m.Text == "안녕 **야" && m.From == "Ash" + run), 5), string.Join(" | ", chatB.Select(WanderText.ChatLine)));
        Check("NPC 가 보인다", await WaitAsync(() => ca.Entities.All.Values.Any(e => e.Kind == WorldEntityKinds.Npc), 5));
        // 골드는 맵에 흩어져 있다 — 시야에 없으면 맵 가운데 쪽 여기저기로 걸어 본다
        bool GoldInView() => ca.Entities.All.Values.Any(e => e.Kind == WorldEntityKinds.Gold);
        var spots = new[] { (60f, 60f), (130f, 60f), (130f, 130f), (60f, 130f) };
        for (var i = 0; i < spots.Length && !await WaitAsync(GoldInView, 2); i++)
        {
            var (sx, sz) = spots[i];
            await WaitAsync(() => a.StepToward(sx, sz, 0.05) || GoldInView(), 20, stepping: true);
        }

        Check("골드가 보인다", GoldInView());

        // 4) 이동 — B 가 걸으면 A 화면에서 B 가 (보간해서) 움직인다
        ca.Entities.TryGet(cb.EntityId, out var seen);
        var startX = seen?.X ?? 0;
        var targetX = cb.Movement.X + 4;
        Check("B 가 4m 걷는다 (예측 · 확인)", await WaitAsync(() => b.StepToward(targetX, cb.Movement.Z, 0.05), 5, stepping: true));
        Check("A 가 B 의 이동을 받음", await WaitAsync(() => ca.Entities.TryGet(cb.EntityId, out var e) && Math.Abs(e.X - startX) > 3, 5));
        Check("보간 위치가 앞뒤 틱 사이", ca.Entities.TryGetRenderPosition(cb.EntityId, out var rx, out _) && rx >= Math.Min(startX, targetX) - 0.5f && rx <= Math.Max(startX, targetX) + 0.5f);
        Check("이동 보정 없음 (정상 속도)", cb.Movement.Corrections == 0, $"보정 {cb.Movement.Corrections}");
        Check("왕복 시간 측정 (ping)", await WaitAsync(() => ca.RoundTripMilliseconds >= 0, 5), $"{ca.RoundTripMilliseconds}ms");

        // 5) 골드 줍기 → 원장
        var picked = 0u;
        ca.GoldPicked += g => picked += g.Amount;
        var walletBefore = await a.WalletGoldAsync() ?? -1;
        var gotGold = false;
        for (var attempt = 0; attempt < 5 && picked == 0; attempt++)
        {
            var gold = ca.Entities.All.Values.Where(e => e.Kind == WorldEntityKinds.Gold)
                .OrderBy(e => (e.X - ca.Movement.X) * (e.X - ca.Movement.X) + (e.Z - ca.Movement.Z) * (e.Z - ca.Movement.Z)).FirstOrDefault();
            if (gold is null) break;
            var (gx, gz) = (gold.X, gold.Z);
            await WaitAsync(() => a.StepToward(gx, gz, 0.05) || picked > 0, 15, stepping: true);
            gotGold = await WaitAsync(() => picked > 0, 2);
        }

        Check("골드를 밟으면 줍는다 (GoldPickup)", gotGold, $"{picked}");
        Check("주운 골드가 원장에 묶여 반영 (10초 이내)", await WaitAsync(async () => (await a.WalletGoldAsync() ?? -1) >= walletBefore + picked, 15), $"전 {walletBefore}, 주움 {picked}");

        // 5.5) 사냥 — 슬라임을 잡으면 경험치 · 골드 · 젤리(원장), 젤리는 낄 수 없다
        Check("내 HP 를 받음 (Vitals)", await WaitAsync(() => ca.Combat.MaxHp > 0 && ca.Combat.Hp == ca.Combat.MaxHp, 5), $"{ca.Combat.Hp}/{ca.Combat.MaxHp}");
        Check("레벨 · 가방을 받음 (Progress · Inventory)", await WaitAsync(() => ca.Combat.Level >= 1 && ca.Combat.ExpToNext > 0, 5), $"레벨 {ca.Combat.Level}");
        Check("몬스터가 보인다", await WaitAsync(() => WanderSession.NearestMonster(ca) is not null, 5));
        var hits = new System.Collections.Generic.List<Neo.World.Protocol.CombatEvent>();
        var loot = new System.Collections.Generic.List<Neo.World.Protocol.LootReceived>();
        var gained = 0u;
        ca.Combat.CombatEvent += hits.Add;
        ca.Combat.LootReceived += loot.Add;
        ca.Combat.ProgressChanged += p => gained += p.Gained;
        var prey = WanderSession.NearestMonster(ca);
        if (prey is not null)
        {
            var preyId = prey.Id;
            Check("타깃을 고르면 서버가 HP 를 알려 줌 (TargetInfo)", ca.SelectTarget(preyId) && await WaitAsync(() => ca.Combat.TargetId == preyId && ca.Combat.TargetMaxHp > 0, 5));
            var killed = await WaitAsync(() => a.HuntStep(preyId, 0.05) && hits.Any(h => h.TargetId == preyId && (h.Flags & (byte)WorldCombatFlags.Killed) != 0), 40, stepping: true);
            Check("다가가 스킬로 잡는다 (CombatEvent · 처치)", killed, $"맞힘 {hits.Count(h => h.SourceId == ca.EntityId)}");
            Check("경험치를 얻음 (Progress)", await WaitAsync(() => gained >= 20, 5), $"{gained}");
            Check("보상 (골드 · 젤리, 원장 반영 뒤)", await WaitAsync(() => loot.Any(l => l.Gold > 0 && l.Items.Any(i => i.ItemId == WanderItems.SlimeJelly)), 10), string.Join(" | ", loot.Select(l => $"{l.Gold} {string.Join(",", l.Items.Select(i => i.ItemId))}")));
            Check("가방에 젤리", await WaitAsync(() => ca.Combat.Items.TryGetValue(WanderItems.SlimeJelly, out var n) && n > 0, 5));
            var equip = new System.Collections.Generic.List<Neo.World.Protocol.EquipResult>();
            ca.Combat.EquipResult += equip.Add;
            ca.Equip(WanderItems.SlimeJelly);
            Check("젤리는 낄 수 없다 (EquipResult 2)", await WaitAsync(() => equip.Count == 1, 5) && equip[0].Code == WorldEquipResultCodes.NotEquippable);
            if (ca.Combat.Items.ContainsKey(WanderItems.WoodenSword))
            {
                var before = ca.Combat.Attack;
                ca.Equip(WanderItems.WoodenSword);
                Check("나무 검을 끼면 공격력 +15", await WaitAsync(() => ca.Combat.Attack == before + 15, 5), $"{before} → {ca.Combat.Attack}");
            }
        }

        // 5.7) 퀘스트 (M8) — 시작점 남쪽의 장로: 받을 수 있는 것 · 처치 목표 · 모으기 목표(가방에서 센다) · 버리기
        Check("퀘스트 정의 · NPC 를 받음 (QuestCatalog)", await WaitAsync(() => ca.Quests.Definitions.Count >= 4 && ca.Quests.NpcsOn(1).Any(), 5), $"{ca.Quests.Definitions.Count}");
        var elder = ca.Quests.NpcsOn(1).First();
        await WaitAsync(() => a.StepToward(elder.X, elder.Z - 1.5f, 0.05), 40, stepping: true);
        var questResults = new System.Collections.Generic.List<Neo.World.Protocol.QuestResult>();
        ca.Quests.Result += questResults.Add;
        ca.TalkToNpc(elder.Id);
        Check("장로에게 말하면 받을 수 있는 퀘스트 (QuestDialog)", await WaitAsync(() => ca.Quests.Dialog is { } d && d.NpcId == elder.Id && d.Offers.Contains(WanderQuests.Slimes), 5), string.Join(",", ca.Quests.Dialog?.Offers ?? new()));
        ca.AcceptQuest(WanderQuests.Slimes);
        ca.AcceptQuest(WanderQuests.Jelly);
        Check("슬라임 퇴치 · 젤리 모으기를 받음", await WaitAsync(() => ca.Quests.Active.ContainsKey(WanderQuests.Slimes) && ca.Quests.Active.ContainsKey(WanderQuests.Jelly), 5), string.Join(" | ", questResults.Select(r => $"{r.Action}:{r.Code}")));
        var jelly = ca.Combat.Items.TryGetValue(WanderItems.SlimeJelly, out var heldJelly) ? (int)heldJelly : 0;
        Check("모으기 목표 = 가방의 젤리", ca.Quests.Active[WanderQuests.Jelly].Count(0) == Math.Min(5, jelly), $"{ca.Quests.Active[WanderQuests.Jelly].Count(0)} / 가방 {jelly}");
        var slime = WanderSession.NearestMonster(ca);
        if (slime is not null)
        {
            var slimeId = slime.Id;
            await WaitAsync(() => a.HuntStep(slimeId, 0.05), 40, stepping: true);
        }

        Check("슬라임을 잡으면 처치 목표가 오른다 (QuestUpdated)", await WaitAsync(() => ca.Quests.Active.TryGetValue(WanderQuests.Slimes, out var p) && p.Count(0) >= 1, 10));
        ca.AbandonQuest(WanderQuests.Jelly);
        Check("버리면 목록에서 빠진다", await WaitAsync(() => !ca.Quests.Active.ContainsKey(WanderQuests.Jelly), 5));

        // 5.8) 거래 (M8) — B 가 A 옆으로 와서 A 의 신청을 받는다. A 는 젤리 하나, B 는 아무것도 → 둘 다 잠그고 확정
        await WaitAsync(() => b.StepToward(ca.Movement.X + 2, ca.Movement.Z, 0.05), 60, stepping: true);
        var tradeClosed = new System.Collections.Generic.List<Neo.World.Protocol.TradeClosed>();
        ca.Trade.Closed += tradeClosed.Add;
        ca.RequestTrade("birch" + run);
        Check("B 가 거래 신청을 받음 (TradeRequested)", await WaitAsync(() => cb.Trade.Requests.Count == 1, 5));
        cb.RespondTrade(cb.Trade.Requests[0].TradeId, accept: true);
        Check("수락하면 둘 다 거래 창 (TradeState)", await WaitAsync(() => ca.Trade.IsOpen && cb.Trade.IsOpen, 5));
        var jellyBefore = cb.Combat.Items.TryGetValue(WanderItems.SlimeJelly, out var bj) ? bj : 0u;
        ca.OfferTrade(0, new[] { new System.Collections.Generic.KeyValuePair<ushort, uint>(WanderItems.SlimeJelly, 1) });
        Check("B 화면에 A 의 제안", await WaitAsync(() => cb.Trade.Current?.TheirItems.Count == 1, 5));
        ca.LockTrade();
        cb.LockTrade();
        Check("둘 다 잠그면 확정할 수 있다", await WaitAsync(() => ca.Trade.CanConfirm && cb.Trade.CanConfirm, 5));
        ca.ConfirmTrade();
        cb.ConfirmTrade();
        Check("확정하면 원장 작업 하나로 주고받기 (TradeClosed 완료)", await WaitAsync(() => tradeClosed.Count == 1, 5) && tradeClosed[0].Reason == WorldTradeCloseReasons.Completed, string.Join(",", tradeClosed.Select(t => t.Reason)));
        Check("B 가방에 젤리가 들어옴", await WaitAsync(() => cb.Combat.Items.TryGetValue(WanderItems.SlimeJelly, out var n) && n == jellyBefore + 1, 5));

        // 5.9) 길드 · 계정 창고 (M9) — A 가 사냥해 골드 11(만들기 5 · 금고 1 · 창고 1 · 우편 1+2 · 경매 1)을 모아 길드를 만들고 B 를 초대, 길드 채팅 · 금고. A 는 창고지기에게서 창고를 연다
        Check("창고지기 목록을 받음 (StorageCatalog)", await WaitAsync(() => ca.Storage.Npcs.Count == 2 && ca.Storage.Slots > 0, 5), $"{ca.Storage.Npcs.Count}");
        uint huntId = 0;
        await WaitAsync(() =>
        {
            if (ca.Combat.Gold >= 11 && ca.Combat.Items.TryGetValue(WanderItems.SlimeJelly, out var jellies) && jellies >= 2) return true;
            if (huntId == 0 || a.HuntStep(huntId, 0.05)) huntId = WanderSession.NearestMonster(ca)?.Id ?? 0;
            return false;
        }, 240, stepping: true);
        var guildResults = new System.Collections.Generic.List<Neo.World.Protocol.GuildResult>();
        ca.Guild.Result += guildResults.Add;
        ca.CreateGuild("들판" + run[..4]);
        Check("길드를 만든다 (원장에서 5 골드)", await WaitAsync(() => ca.Guild.InGuild && ca.Guild.RankOf(ca.CharacterId) == WorldGuildRanks.Master, 5), $"골드 {ca.Combat.Gold} · {string.Join(",", guildResults.Select(r => $"{r.Action}:{r.Code}"))}");
        ca.InviteToGuild("birch" + run);
        Check("B 가 길드 초대를 받음 (GuildInvited)", await WaitAsync(() => cb.Guild.Invites.Count == 1, 5));
        cb.RespondGuildInvite(cb.Guild.Invites[0].GuildId, accept: true);
        Check("수락하면 둘 다 길드원 (GuildState)", await WaitAsync(() => ca.Guild.Members.Count == 2 && cb.Guild.Members.Count == 2 && cb.Guild.GuildId == ca.Guild.GuildId, 5));
        Check("길드원 접속 상태 ●", ca.Guild.TryGetMember(cb.CharacterId, out var bm) && bm.Online);
        cb.SayToGuild("길드 좋아");
        Check("길드 채팅이 A 에게", await WaitAsync(() => chatA.Any(m => m.Channel == WorldChatChannels.Guild && m.Text == "길드 좋아" && m.From == "Birch" + run), 5));
        ca.DepositToGuild(1);
        Check("금고에 넣으면 B 도 안다 (GuildBank)", await WaitAsync(() => cb.Guild.Bank == 1, 5), $"{cb.Guild.Bank}");
        var keeper = ca.Storage.Npcs.First(n => n.MapId == 1);
        await WaitAsync(() => a.StepToward(keeper.X - 2, keeper.Z, 0.05), 40, stepping: true);
        ca.OpenStorage(keeper.Id);
        Check("창고지기 옆에서 계정 창고를 연다 (StorageContents)", await WaitAsync(() => ca.Storage.IsOpen && ca.Storage.OpenNpcId == keeper.Id, 5));
        var walletBeforeStorage = ca.Combat.Gold;
        ca.DepositToStorage(1);
        Check("골드 1 을 넣는다 (원장 작업 하나)", await WaitAsync(() => ca.Storage.Gold == 1 && ca.Combat.Gold == walletBeforeStorage - 1, 5), $"창고 {ca.Storage.Gold} · 지갑 {ca.Combat.Gold}");
        ca.WithdrawFromStorage(1);
        Check("다시 꺼낸다", await WaitAsync(() => ca.Storage.Gold == 0 && ca.Combat.Gold == walletBeforeStorage, 5), $"창고 {ca.Storage.Gold} · 지갑 {ca.Combat.Gold}");

        // 5.95) 우편 · 경매장 (M10) — A 가 B 에게 골드 2 를 우편으로, B 가 받아 A 가 올린 젤리를 즉시 구매. 물건은 B 에게, 대금은 A 에게 우편으로
        Check("우편함 · 경매인 목록을 받음 (MailCatalog · AuctionCatalog)", ca.Mail.Available && ca.Auction.Available && ca.Mail.Npcs.Count == 2 && ca.Auction.Durations.Count == 3, $"{ca.Mail.Npcs.Count} · {ca.Auction.Durations.Count}");
        await WaitAsync(() => a.StepToward(92, 91, 0.05), 40, stepping: true);
        await WaitAsync(() => b.StepToward(92, 91, 0.05), 40, stepping: true);
        var arrivedB = 0;
        cb.Mail.Arrived += _ => arrivedB++;
        var mailResults = new System.Collections.Generic.List<Neo.World.Protocol.MailResult>();
        ca.Mail.Result += mailResults.Add;
        ca.SendMail("birch" + run, "용돈", "젤리를 사 줘", gold: 2);
        Check("A 가 골드 2 를 붙여 우편을 보냄", await WaitAsync(() => mailResults.Any(r => r.Action == WorldMailActions.Send && r.Code == WorldMailResultCodes.Ok), 5), string.Join(",", mailResults.Select(r => $"{r.Action}:{r.Code}")));
        Check("B 에게 새 우편 알림 (MailArrived)", await WaitAsync(() => arrivedB == 1, 5));
        cb.RequestMail();
        Check("B 의 목록에 첨부가 보인다 (MailList)", await WaitAsync(() => cb.Mail.Mails.Count == 1 && cb.Mail.Mails[0] is { Gold: 2, Claimable: true, Subject: "용돈" }, 5));
        var goldB = cb.Combat.Gold;
        if (cb.Mail.Mails.Count > 0) cb.ClaimMail(cb.Mail.Mails[0].Id);
        Check("B 가 첨부를 받음", await WaitAsync(() => cb.Combat.Gold == goldB + 2, 5), $"{goldB} → {cb.Combat.Gold}");
        var auctionResults = new System.Collections.Generic.List<Neo.World.Protocol.AuctionResult>();
        ca.Auction.Result += auctionResults.Add;
        cb.Auction.Result += auctionResults.Add;
        ca.CreateAuction(WanderItems.SlimeJelly, 1, startPrice: 1, buyout: 2);
        Check("A 가 젤리를 경매에 올림 (올리는 값 1 골드)", await WaitAsync(() => auctionResults.Any(r => r.Action == WorldAuctionActions.Create && r.Code == WorldAuctionResultCodes.Ok), 5), string.Join(",", auctionResults.Select(r => $"{r.Action}:{r.Code}")));
        cb.SearchAuctions(text: "젤리", sort: WorldAuctionSorts.Newest);
        Check("B 가 이름으로 찾음 (AuctionPage)", await WaitAsync(() => cb.Auction.Auctions.Any(x => x.SellerName == "Ash" + run && x.Buyout == 2), 5));
        var jellyB = cb.Combat.Items.TryGetValue(WanderItems.SlimeJelly, out var jb) ? jb : 0u;
        var offer = cb.Auction.Auctions.FirstOrDefault(x => x.SellerName == "Ash" + run);
        if (!string.IsNullOrEmpty(offer.Id)) cb.BuyoutAuction(offer.Id);
        Check("B 가 즉시 구매", await WaitAsync(() => auctionResults.Any(r => r.Action == WorldAuctionActions.Buyout && r.Code == WorldAuctionResultCodes.Ok), 5), string.Join(",", auctionResults.Select(r => $"{r.Action}:{r.Code}")));
        Check("물건이 B 의 우편으로", await WaitAsync(() => { cb.RequestMail(); return cb.Mail.Mails.Any(m => m.Kind == WorldMailKinds.AuctionWon && m.Claimable); }, 5));
        var won = cb.Mail.Mails.FirstOrDefault(m => m.Kind == WorldMailKinds.AuctionWon);
        if (!string.IsNullOrEmpty(won.Id)) cb.ClaimMail(won.Id);
        Check("B 가방에 산 젤리", await WaitAsync(() => cb.Combat.Items.TryGetValue(WanderItems.SlimeJelly, out var n) && n == jellyB + 1, 5));
        Check("대금이 A 의 우편으로", await WaitAsync(() => { ca.RequestMail(); return ca.Mail.Mails.Any(m => m.Kind == WorldMailKinds.AuctionSold && m.Gold == 2); }, 5));
        var sold = ca.Mail.Mails.FirstOrDefault(m => m.Kind == WorldMailKinds.AuctionSold);
        var goldA = ca.Combat.Gold;
        if (!string.IsNullOrEmpty(sold.Id)) ca.ClaimMail(sold.Id);
        Check("A 가 대금을 받음", await WaitAsync(() => ca.Combat.Gold == goldA + 2, 5), $"{goldA} → {ca.Combat.Gold}");

        // 6) 동쪽으로 걸어 맵 2 (숲) — 심리스 경계: 로딩도, 번호 바뀜도 없다
        var zoneChanged = false;
        var meadowId = ca.EntityId;
        var corrections = ca.Movement.Corrections;
        ca.ZoneChanged += _ => zoneChanged = true;
        await WaitAsync(() => a.StepToward(187, 96, 0.05), 60, stepping: true);
        Check("경계 앞에서 숲의 것이 보인다", await WaitAsync(() => ca.Entities.All.Values.Any(e => e.X > 192.5f), 5));
        await WaitAsync(() => a.StepToward(206, 96, 0.05), 20, stepping: true);
        Check("동쪽으로 걸으면 숲(맵 2)으로", await WaitAsync(() => ca.Zone?.MapId == 2, 5), $"맵 {ca.Zone?.MapId}");
        Check("걸어서 넘었다 (존 이동 · 다시 채우기 없음)", ca.Crossings == 1 && ca.Transfers == 0 && !zoneChanged, $"넘기 {ca.Crossings} · 이동 {ca.Transfers} · 바뀜 {zoneChanged}");
        Check("위치 · 엔터티 번호가 그대로 이어진다", ca.EntityId == meadowId && MathF.Abs(ca.Movement.X - 206) < 0.2f && ca.Movement.Corrections == corrections, $"x {ca.Movement.X:0.0} · 보정 {ca.Movement.Corrections - corrections}");
        Check("A 가 떠나자 B 화면에서 사라짐", await WaitAsync(() => !cb.Entities.TryGet(meadowId, out _), 5));
        cb.Whisper("ash" + run, "숲은 어때?");
        Check("숲의 A 에게 귓속말 (서버를 나눴으면 다른 존 서버)", await WaitAsync(() => chatA.Any(m => m.Channel == WorldChatChannels.Whisper && m.Text == "숲은 어때?" && m.From == "Birch" + run), 5));
        Check("숲으로 가도 길드는 그대로 (접속 ●)", await WaitAsync(() => ca.Guild.InGuild && cb.Guild.TryGetMember(ca.CharacterId, out var am) && am.Online, 5));
        cb.SayToGuild("숲까지 들려?");
        Check("길드 채팅이 숲의 A 에게 (다른 존 서버)", await WaitAsync(() => chatA.Any(m => m.Channel == WorldChatChannels.Guild && m.Text == "숲까지 들려?"), 5));

        // 6.5) 파티 — 숲의 A 가 초원의 B 를 이름으로 초대 (서버를 나눴으면 다른 존 서버), 파티 채팅 · 위치/HP, 동굴 던전
        cb.InviteToParty("ash" + run); // 파티장이 아닌 쪽의 초대도 된다 — 파티가 없으면 누구나
        Check("A 가 파티 초대를 받음", await WaitAsync(() => ca.Party.Invites.Count == 1, 5));
        ca.RespondPartyInvite(ca.Party.Invites[0].FromId, accept: false);
        var declined = new System.Collections.Generic.List<Neo.World.Protocol.PartyResult>();
        cb.Party.Result += declined.Add;
        Check("거절하면 B 에게 알림", await WaitAsync(() => declined.Any(r => r.Code == WorldPartyResultCodes.Declined), 5));
        ca.InviteToParty("birch" + run);
        Check("B 가 A 의 초대를 받음", await WaitAsync(() => cb.Party.Invites.Count == 1, 5));
        cb.RespondPartyInvite(cb.Party.Invites[0].FromId, accept: true);
        Check("수락하면 둘 다 파티 (파티장 A)", await WaitAsync(() => ca.Party.Members.Count == 2 && cb.Party.Members.Count == 2 && ca.Party.IsLeader(ca.CharacterId), 5));
        cb.SayToParty("파티 좋아");
        Check("파티 채팅이 숲의 A 에게", await WaitAsync(() => chatA.Any(m => m.Channel == WorldChatChannels.Party && m.Text == "파티 좋아" && m.From == "Birch" + run), 5));
        Check("A 가 초원의 B 위치 · HP 를 안다 (PartyVitals)", await WaitAsync(() => ca.Party.TryGetVitals(cb.CharacterId, out var v) && v.MapId == 1 && v.HpPct > 0, 5));
        await WaitAsync(() => a.StepToward(203, 60, 0.05) || ca.Zone?.MapId == 3, 20, stepping: true);
        Check("파티장이 동굴 입구로 가면 던전(맵 3 인스턴스)", await WaitAsync(() => ca.Zone?.MapId == 3 && ca.Zone.Instance != 0, 5), $"맵 {ca.Zone?.MapId} #{ca.Zone?.Instance}");
        Check("B 는 A 가 던전에 있는 것을 안다", await WaitAsync(() => cb.Party.TryGetVitals(ca.CharacterId, out var v) && v.MapId == 3 && v.Instance == ca.Zone?.Instance, 5));
        cb.LeaveParty();
        Check("B 가 떠나면 해산", await WaitAsync(() => !ca.Party.InParty && !cb.Party.InParty, 5));
        await WaitAsync(() => a.StepToward(48, 94.5f, 0.05) || ca.Zone?.MapId == 2, 20, stepping: true);
        Check("동굴 출구로 숲의 입구 앞으로", await WaitAsync(() => ca.Zone?.MapId == 2 && ca.Movement.Z > 62, 5), $"맵 {ca.Zone?.MapId} z {ca.Movement.Z:0.0}");

        // 7.5) 길드 정리 — 금고를 비우고 길드장을 B 에게 넘긴 뒤 A 는 떠나고 B 가 해산 (숲 ↔ 초원, 서버를 나눴으면 서버 사이)
        ca.WithdrawFromGuild(1);
        Check("길드장은 금고에서 꺼낼 수 있다", await WaitAsync(() => ca.Guild.Bank == 0 && cb.Guild.Bank == 0, 5), $"{ca.Guild.Bank}");
        ca.TransferGuild(cb.CharacterId);
        Check("길드장을 넘기면 B 가 길드장", await WaitAsync(() => cb.Guild.RankOf(cb.CharacterId) == WorldGuildRanks.Master && ca.Guild.RankOf(ca.CharacterId) == WorldGuildRanks.Officer, 5));
        ca.LeaveGuild();
        Check("A 가 떠난다", await WaitAsync(() => !ca.Guild.InGuild && cb.Guild.Members.Count == 1, 5));
        cb.DisbandGuild();
        Check("B 가 해산", await WaitAsync(() => !cb.Guild.InGuild, 5));

        // 7) 같은 계정이 다른 기기로 들어오면 앞 연결이 끊긴다
        var kicked = false;
        cb.Kicked += _ => kicked = true;
        using (var b2 = new WanderSession(_server, _queue, "scenario-b-" + run, tokenProfile: "scenario-b2-" + run, webSocket: _webSocket, tlsPin: _tlsPin))
        {
            Check("같은 기기 자격 → 같은 계정", (await b2.SignInAsync()).IsSuccess && b2.User?.Id == b.User?.Id);
            var again = await b2.EnterAsync((await b2.CharactersAsync())[0]);
            Check("다른 기기로 다시 입장", again.IsSuccess, again.Error?.Message);
            Check("앞 연결은 kick", await WaitAsync(() => kicked, 5));
            Check("kick 은 재접속하지 않음", cb.State == WorldConnectionState.Closed && cb.Reconnects == 0, cb.State.ToString());
        }

        Check("월드 메시지 콜백이 메인 스레드에서", mainThread);
    }

    private void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _passed++;
        else _failed++;
        GD.Print($"{(ok ? "[PASS]" : "[FAIL]")} {name}{(ok || detail is null ? "" : " — " + detail)}");
    }

    /// <summary>조건이 될 때까지 메인 스레드 큐를 비우며 기다린다 (<paramref name="stepping"/> 이면 20Hz 로 조건 함수를 부른다 — 걷기).</summary>
    private async Task<bool> WaitAsync(Func<bool> condition, double seconds, bool stepping = false)
        => await WaitAsync(() => Task.FromResult(condition()), seconds, stepping);

    private async Task<bool> WaitAsync(Func<Task<bool>> condition, double seconds, bool stepping = false)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        var sinceCheck = DateTime.MinValue;
        while (DateTime.UtcNow < until)
        {
            _queue.Drain();
            if (stepping || DateTime.UtcNow - sinceCheck > TimeSpan.FromMilliseconds(200))
            {
                sinceCheck = DateTime.UtcNow;
                if (await condition()) return true;
            }

            await Task.Delay(50);
        }

        _queue.Drain();
        return await condition();
    }
}
