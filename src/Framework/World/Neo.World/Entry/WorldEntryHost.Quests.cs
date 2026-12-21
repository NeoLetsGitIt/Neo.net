using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Neo.Economy.Contracts;
using Neo.World.Characters;
using Neo.World.Protocol;
using Neo.World.Quest;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 퀘스트 (M8, docs/MMORPG_SERVER_DESIGN.md §10) — 정의는 데이터(<see cref="WorldQuestOptions"/>), 진행은 캐릭터 진행에 (지연 저장 — 주기 · 퇴장).
/// <list type="bullet">
/// <item>NPC 는 맵 위의 자리 — 받기 · 대화 · 반납은 그 맵 · <see cref="WorldQuestOptions.TalkRange"/> 안에서 (존 틱에 위치를 묻는다)</item>
/// <item>처치 목표: 잡은 사람과 경험치를 나눈 근처 파티원 (존 틱 스레드), 대화 목표: <c>QuestTalk</c>, 모으기 목표: 가방(원장)에 있는 수 — 거래 창에 올린 것은 빼고 센다</item>
/// <item>반납: 모은 아이템을 내고 보상 골드 · 아이템을 받는 것을 <b>원장 작업 하나</b>로 (사유 <c>world.quest</c>, 참조 <c>{캐릭터}:quest:{ID}:{몇 번째}</c> — 다시 보내도 한 번만), 경험치는 캐릭터 진행</item>
/// </list>
/// 진행 저장: <see cref="CharacterProgress.ActiveQuests"/>(퀘스트 ID → 목표별 수 — 모으기는 0), 끝낸 횟수는 <see cref="CharacterProgress.Quests"/>.
/// </summary>
public sealed partial class WorldEntryHost
{
    private const int TurnInAttempts = 3;
    private readonly ConcurrentDictionary<(string UserId, ushort Quest), byte> _turningIn = new();
    private QuestCatalog? _catalog; // 정의는 바뀌지 않는다 — 처음 보낼 때 한 번 만든다

    private WorldQuestOptions QuestOptions => _world.Quests;

    private bool QuestsEnabled => _persistence is not null && QuestOptions.Quests.Count > 0;

    /// <summary>퀘스트를 끝냈다 (반납 · 보상 반영 뒤): 사용자 ID, 퀘스트 ID. 지표 · 테스트용.</summary>
    public event Action<string, ushort>? QuestCompleted;

    // ── 클라이언트 요청 (I/O 스레드 — 기다리지 않는다) ──────────────

    internal void OnQuestTalk(IWorldSession session, ushort npcId) => RunQuest(session, QuestActions.Talk, 0, player => TalkAsync(player, npcId));

    internal void OnQuestAccept(IWorldSession session, ushort questId) => RunQuest(session, QuestActions.Accept, questId, player => AcceptQuestAsync(player, questId));

    internal void OnQuestAbandon(IWorldSession session, ushort questId) => RunQuest(session, QuestActions.Abandon, questId, player =>
    {
        AbandonQuest(player, questId);
        return Task.CompletedTask;
    });

    internal void OnQuestTurnIn(IWorldSession session, ushort questId) => RunQuest(session, QuestActions.TurnIn, questId, player => TurnInAsync(player, questId));

    private void RunQuest(IWorldSession session, byte action, ushort questId, Func<WorldPlayer, Task> work)
    {
        if (!_bySession.TryGetValue(session.Id, out var player))
        {
            return;
        }

        if (!QuestsEnabled)
        {
            SendQuestResult(player, action, QuestResultCodes.Unavailable, questId);
            return;
        }

        if (player.Character is null)
        {
            SendQuestResult(player, action, QuestResultCodes.Loading, questId);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await work(player).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "퀘스트 요청 실패: {UserId} 동작 {Action} 퀘스트 {Quest}", player.UserId, action, questId);
                SendQuestResult(player, action, QuestResultCodes.Failed, questId);
            }
        });
    }

    // ── 대화 · 받기 · 버리기 ───────────────────────────────────

    private async Task TalkAsync(WorldPlayer player, ushort npcId)
    {
        var npc = QuestOptions.FindNpc(npcId);
        if (npc is null || !await NearNpcAsync(player, npc).ConfigureAwait(false))
        {
            SendQuestResult(player, QuestActions.Talk, npc is null ? QuestResultCodes.UnknownNpc : QuestResultCodes.TooFar, 0);
            return;
        }

        var character = player.Character!;

        // 대화 목표가 오른다
        foreach (var quest in QuestOptions.Quests)
        {
            if (quest.Objectives.Exists(o => o.Kind == QuestObjectiveKinds.Talk && o.Target == npcId))
            {
                AdvanceQuest(player, character, quest, QuestObjectiveKinds.Talk, npcId, 1);
            }
        }

        var dialog = new QuestDialog { NpcId = npcId };
        foreach (var quest in QuestOptions.Quests)
        {
            if (quest.Giver == npcId && CanAccept(character, quest) == QuestResultCodes.Ok)
            {
                dialog.Offers.Add(quest.Id);
            }

            if (quest.ResolvedTurnIn == npcId && EntryOf(player, character, quest) is { State: QuestStates.Ready })
            {
                dialog.TurnIns.Add(quest.Id);
            }
        }

        SendToPlayer(player, dialog);
        SendQuestResult(player, QuestActions.Talk, QuestResultCodes.Ok, 0);
    }

    private async Task AcceptQuestAsync(WorldPlayer player, ushort questId)
    {
        var quest = QuestOptions.Find(questId);
        var character = player.Character!;
        var code = quest is null ? QuestResultCodes.UnknownQuest : CanAccept(character, quest);
        if (code == QuestResultCodes.Ok && !await NearNpcAsync(player, QuestOptions.FindNpc(quest!.Giver)!).ConfigureAwait(false))
        {
            code = QuestResultCodes.TooFar;
        }

        if (code == QuestResultCodes.Ok)
        {
            // 확인과 넣기를 캐릭터 잠금 하나 안에서 (같은 퀘스트를 동시에 두 번 받지 않게)
            character.Update(c =>
            {
                code = CanAcceptLocked(c, quest!);
                if (code == QuestResultCodes.Ok)
                {
                    c.Progress.ActiveQuests[Key(quest!.Id)] = new List<int>(new int[quest.Objectives.Count]);
                }
            });
        }

        SendQuestResult(player, QuestActions.Accept, code, questId);
        if (code == QuestResultCodes.Ok)
        {
            SendQuestUpdate(player, character, quest!);
            _logger.LogDebug("퀘스트 받음: {UserId} {Quest}", player.UserId, questId);
        }
    }

    private void AbandonQuest(WorldPlayer player, ushort questId)
    {
        var removed = false;
        player.Character!.Update(c => removed = c.Progress.ActiveQuests.Remove(Key(questId)));
        SendQuestResult(player, QuestActions.Abandon, removed ? QuestResultCodes.Ok : QuestResultCodes.NotActive, questId);
        if (removed)
        {
            SendToPlayer(player, new QuestUpdated { Id = questId, State = QuestStates.None });
        }
    }

    /// <summary>받을 수 있는지 (레벨 · 선행 · 이미 진행 · 이미 끝냄 · 목록 가득) — 캐릭터 잠금 밖에서.</summary>
    private byte CanAccept(WorldCharacterState character, QuestDefinition quest) => character.Read(c => CanAcceptLocked(c, quest));

    /// <summary><see cref="CanAccept"/> 의 본문 — <c>Read</c> · <c>Update</c> 안에서.</summary>
    private byte CanAcceptLocked(WorldCharacterState c, QuestDefinition quest)
    {
        var progress = c.Progress;
        return Math.Max(1, c.Level) < quest.MinLevel ? QuestResultCodes.LevelTooLow
            : quest.Requires.Exists(r => progress.Quests.GetValueOrDefault(Key(r)) <= 0) ? QuestResultCodes.Prerequisite
            : progress.ActiveQuests.ContainsKey(Key(quest.Id)) ? QuestResultCodes.AlreadyActive
            : !quest.Repeatable && progress.Quests.GetValueOrDefault(Key(quest.Id)) > 0 ? QuestResultCodes.AlreadyCompleted
            : progress.ActiveQuests.Count >= QuestOptions.MaxActive ? QuestResultCodes.LogFull
            : QuestResultCodes.Ok;
    }

    // ── 진행 ──────────────────────────────────────────────────

    /// <summary>몬스터를 잡았다 (존 틱 스레드): 잡은 사람 · 나눈 파티원의 처치 목표.</summary>
    private void CreditKill(IReadOnlyList<WorldPlayer> group, int monsterType)
    {
        if (!QuestsEnabled)
        {
            return;
        }

        foreach (var member in group)
        {
            if (member.Character is not { } character)
            {
                continue;
            }

            foreach (var quest in QuestOptions.Quests)
            {
                if (quest.Objectives.Exists(o => o.Kind == QuestObjectiveKinds.Kill && o.Target == monsterType))
                {
                    AdvanceQuest(member, character, quest, QuestObjectiveKinds.Kill, (ushort)monsterType, 1);
                }
            }
        }
    }

    /// <summary>진행 중인 그 퀘스트의 (종류 · 대상) 목표를 올린다 (목표 수까지). 바뀌면 <c>QuestUpdated</c>.</summary>
    private void AdvanceQuest(WorldPlayer player, WorldCharacterState character, QuestDefinition quest, byte kind, ushort target, int amount)
    {
        var changed = false;
        character.Update(c =>
        {
            if (!c.Progress.ActiveQuests.TryGetValue(Key(quest.Id), out var counts))
            {
                return;
            }

            for (var i = 0; i < quest.Objectives.Count; i++)
            {
                var objective = quest.Objectives[i];
                if (objective.Kind == kind && objective.Target == target)
                {
                    while (counts.Count <= i)
                    {
                        counts.Add(0);
                    }

                    var next = Math.Min(objective.Count, counts[i] + amount);
                    if (next != counts[i])
                    {
                        counts[i] = next;
                        changed = true;
                    }
                }
            }
        });

        if (changed)
        {
            SendQuestUpdate(player, character, quest);
        }
    }

    /// <summary>가방이 바뀌었다 (드롭 · 거래 · 반납): 모으기 목표가 있는 진행 중 퀘스트를 다시 보낸다.</summary>
    private void RefreshCollectQuests(WorldPlayer player)
    {
        if (!QuestsEnabled || player.Character is not { } character)
        {
            return;
        }

        var active = character.Read(c => c.Progress.ActiveQuests.Keys.ToList());
        foreach (var key in active)
        {
            if (ushort.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && QuestOptions.Find(id) is { } quest
                && quest.Objectives.Exists(o => o.Kind == QuestObjectiveKinds.Collect))
            {
                SendQuestUpdate(player, character, quest);
            }
        }
    }

    /// <summary>진행 중인 퀘스트의 지금 상태 (모으기는 가방 — 거래 창에 올린 것은 빼고). 진행 중이 아니면 null.</summary>
    private QuestUpdated? EntryOf(WorldPlayer player, WorldCharacterState character, QuestDefinition quest)
    {
        var counts = character.Read(c => c.Progress.ActiveQuests.TryGetValue(Key(quest.Id), out var list) ? list.ToArray() : null);
        if (counts is null)
        {
            return null;
        }

        Span<int> values = stackalloc int[WorldQuestOptions.MaxObjectives];
        var ready = true;
        for (var i = 0; i < quest.Objectives.Count && i < WorldQuestOptions.MaxObjectives; i++)
        {
            var objective = quest.Objectives[i];
            var have = objective.Kind == QuestObjectiveKinds.Collect
                ? (int)Math.Min(objective.Count, Math.Max(0, Available(player, Combat.FindItem(objective.Target)!.ResolvedCode)))
                : i < counts.Length ? counts[i] : 0;
            values[i] = have;
            ready &= have >= objective.Count;
        }

        return new QuestUpdated
        {
            Id = quest.Id,
            State = ready ? QuestStates.Ready : QuestStates.Active,
            P0 = (ushort)values[0],
            P1 = (ushort)values[1],
            P2 = (ushort)values[2],
            P3 = (ushort)values[3],
        };
    }

    /// <summary>쓸 수 있는 아이템 수 = 가방 − 열린 거래에 올린 것.</summary>
    private long Available(WorldPlayer player, string code) => Owned(player, code) - OfferedInTrade(player.UserId, code);

    // ── 반납 ──────────────────────────────────────────────────

    private async Task TurnInAsync(WorldPlayer player, ushort questId)
    {
        var quest = QuestOptions.Find(questId);
        if (quest is null)
        {
            SendQuestResult(player, QuestActions.TurnIn, QuestResultCodes.UnknownQuest, questId);
            return;
        }

        if (!_turningIn.TryAdd((player.UserId, questId), 0))
        {
            SendQuestResult(player, QuestActions.TurnIn, QuestResultCodes.Busy, questId);
            return;
        }

        try
        {
            var code = await TurnInCoreAsync(player, quest).ConfigureAwait(false);
            SendQuestResult(player, QuestActions.TurnIn, code, questId);
        }
        finally
        {
            _turningIn.TryRemove((player.UserId, questId), out _);
        }
    }

    private async Task<byte> TurnInCoreAsync(WorldPlayer player, QuestDefinition quest)
    {
        var character = player.Character!;
        if (EntryOf(player, character, quest) is not { } entry)
        {
            return QuestResultCodes.NotActive;
        }

        if (entry.State != QuestStates.Ready)
        {
            return QuestResultCodes.NotReady;
        }

        if (!await NearNpcAsync(player, QuestOptions.FindNpc(quest.ResolvedTurnIn)!).ConfigureAwait(false))
        {
            return QuestResultCodes.TooFar;
        }

        // 내는 것(모은 아이템) · 받는 것(골드 · 아이템)을 원장 작업 하나로
        var collected = quest.Objectives.Where(o => o.Kind == QuestObjectiveKinds.Collect)
            .Select(o => (Item: Combat.FindItem(o.Target)!, Count: (long)o.Count)).ToList();
        var rewards = quest.Reward.Items.Select(i => (Item: Combat.FindItem(i.Item)!, Count: (long)i.Count)).ToList();
        if (!HasRoom(player, rewards, collected))
        {
            return QuestResultCodes.BagFull;
        }

        var times = character.Read(c => c.Progress.Quests.GetValueOrDefault(Key(quest.Id)));
        var changes = new Dictionary<(string Kind, string Code), long>();
        foreach (var (item, count) in collected)
        {
            changes[(AssetKinds.Item, item.ResolvedCode)] = changes.GetValueOrDefault((AssetKinds.Item, item.ResolvedCode)) - count;
        }

        foreach (var (item, count) in rewards)
        {
            changes[(AssetKinds.Item, item.ResolvedCode)] = changes.GetValueOrDefault((AssetKinds.Item, item.ResolvedCode)) + count;
        }

        if (quest.Reward.Gold > 0)
        {
            changes[(AssetKinds.Currency, _persistence!.Options.GoldCode)] = quest.Reward.Gold;
        }

        var nonZero = changes.Where(c => c.Value != 0).Select(c => new AssetChange(c.Key.Kind, c.Key.Code, c.Value)).ToList();
        if (nonZero.Count > 0)
        {
            var reference = $"{character.CharacterId}:quest:{quest.Id}:{times + 1}";
            var applied = await ApplyQuestLedgerAsync(character.CharacterId, reference, nonZero).ConfigureAwait(false);
            if (applied != QuestResultCodes.Ok)
            {
                return applied;
            }
        }

        // 원장에 반영됐다 — 메모리 가방 · 진행 · 경험치
        lock (player)
        {
            player.WalletGold += quest.Reward.Gold;
            if (player.Items is { } bag)
            {
                foreach (var change in nonZero.Where(c => c.Kind == AssetKinds.Item))
                {
                    bag[change.Code] = bag.GetValueOrDefault(change.Code) + change.Delta;
                }
            }
        }

        character.Update(c =>
        {
            c.Progress.ActiveQuests.Remove(Key(quest.Id));
            c.Progress.Quests[Key(quest.Id)] = times + 1;
        });

        var completed = new QuestCompleted { QuestId = quest.Id, Exp = (uint)quest.Reward.Exp, Gold = (uint)Math.Min(quest.Reward.Gold, uint.MaxValue) };
        foreach (var (item, count) in rewards)
        {
            completed.Items.Add(new ItemStack { ItemId = item.Id, Count = (uint)count });
        }

        SendToPlayer(player, completed);
        SendToPlayer(player, new QuestUpdated { Id = quest.Id, State = QuestStates.Completed });
        GrantExp(player, character, quest.Reward.Exp);
        SendInventory(player);
        RefreshCollectQuests(player);
        _logger.LogInformation("퀘스트 완료: {UserId} {Quest} ({Times}번째)", player.UserId, quest.Id, times + 1);
        try
        {
            QuestCompleted?.Invoke(player.UserId, quest.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "QuestCompleted 처리기 오류");
        }

        return QuestResultCodes.Ok;
    }

    /// <summary>반납 원장 작업 — 응답을 못 받으면 같은 참조 ID 로 다시 (한 번만 반영).</summary>
    private async Task<byte> ApplyQuestLedgerAsync(string characterId, string reference, List<AssetChange> changes)
    {
        for (var attempt = 1; attempt <= TurnInAttempts; attempt++)
        {
            try
            {
                var result = await _persistence!.Economy.ChangeAsync(characterId, WorldLedgerReasons.Quest, reference, changes).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    return QuestResultCodes.Ok;
                }

                if (result.Error.Code == EconomyErrorCodes.InsufficientBalance)
                {
                    return QuestResultCodes.NotOwned;
                }

                if (result.Error.Code != EconomyErrorCodes.Busy)
                {
                    _logger.LogWarning("퀘스트 보상 반영 거절: {Character} {Reference} {Code}", characterId, reference, result.Error.Code);
                    return QuestResultCodes.Failed;
                }
            }
            catch (Exception ex) when (attempt < TurnInAttempts)
            {
                _logger.LogWarning(ex, "퀘스트 보상 반영 오류 ({Attempt}/{Max}): {Reference} — 같은 참조 ID 로 다시", attempt, TurnInAttempts, reference);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt)).ConfigureAwait(false);
        }

        return QuestResultCodes.Failed;
    }

    // ── 보내기 · 도우미 ────────────────────────────────────────

    /// <summary>입장 · 재접속 뒤 (가방을 읽은 다음): 정의 전체와 내 퀘스트.</summary>
    private void SendQuests(WorldPlayer player)
    {
        if (!QuestsEnabled || player.Character is not { } character)
        {
            return;
        }

        SendToPlayer(player, _catalog ??= BuildCatalog());
        var log = new QuestLog();
        var (active, done) = character.Read(c => (c.Progress.ActiveQuests.Keys.ToList(), c.Progress.Quests.ToList()));
        foreach (var key in active)
        {
            if (ushort.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && QuestOptions.Find(id) is { } quest && EntryOf(player, character, quest) is { } entry)
            {
                log.Active.Add(new QuestEntry { Id = entry.Id, State = entry.State, P0 = entry.P0, P1 = entry.P1, P2 = entry.P2, P3 = entry.P3 });
            }
        }

        foreach (var (key, times) in done)
        {
            if (times > 0 && ushort.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && QuestOptions.Find(id) is not null)
            {
                log.Completed.Add(new QuestDone { Id = id, Times = (ushort)Math.Min(times, ushort.MaxValue) });
            }
        }

        SendToPlayer(player, log);
    }

    private QuestCatalog BuildCatalog()
    {
        var catalog = new QuestCatalog();
        foreach (var quest in QuestOptions.Quests)
        {
            catalog.Quests.Add(new QuestInfo
            {
                Id = quest.Id,
                Name = quest.Name,
                Giver = quest.Giver,
                TurnIn = quest.ResolvedTurnIn,
                MinLevel = (ushort)Math.Clamp(quest.MinLevel, 0, ushort.MaxValue),
                Repeatable = quest.Repeatable,
                Exp = (uint)quest.Reward.Exp,
                Gold = (uint)Math.Min(quest.Reward.Gold, uint.MaxValue),
            });
            for (var i = 0; i < quest.Objectives.Count; i++)
            {
                var objective = quest.Objectives[i];
                catalog.Objectives.Add(new QuestObjectiveInfo { QuestId = quest.Id, Index = (byte)i, Kind = objective.Kind, Target = objective.Target, Count = (ushort)objective.Count });
            }

            foreach (var item in quest.Reward.Items)
            {
                catalog.Rewards.Add(new QuestRewardInfo { QuestId = quest.Id, ItemId = item.Item, Count = (uint)item.Count });
            }
        }

        foreach (var npc in QuestOptions.Npcs)
        {
            catalog.Npcs.Add(new QuestNpcInfo { Id = npc.Id, Name = npc.Name, MapId = npc.MapId, X = (ushort)Math.Clamp(npc.X, 0, ushort.MaxValue), Z = (ushort)Math.Clamp(npc.Z, 0, ushort.MaxValue) });
        }

        return catalog;
    }

    private void SendQuestUpdate(WorldPlayer player, WorldCharacterState character, QuestDefinition quest)
    {
        if (EntryOf(player, character, quest) is { } entry)
        {
            SendToPlayer(player, entry);
        }
    }

    private void SendQuestResult(WorldPlayer player, byte action, byte code, ushort questId)
        => SendToPlayer(player, new QuestResult { Action = action, Code = code, QuestId = questId });

    /// <summary>NPC 와 같은 맵 · 말할 수 있는 거리 안 (존 틱이 위치를 답한다).</summary>
    private async Task<bool> NearNpcAsync(WorldPlayer player, QuestNpcDefinition npc)
    {
        if (await PositionOrNullAsync(player.Session.Id).ConfigureAwait(false) is not { } at || at.Zone.MapId != npc.MapId)
        {
            return false;
        }

        var (dx, dz) = (at.X - npc.X, at.Z - npc.Z);
        return dx * dx + dz * dz <= QuestOptions.TalkRange * QuestOptions.TalkRange;
    }

    private static string Key(ushort questId) => questId.ToString(CultureInfo.InvariantCulture);
}
