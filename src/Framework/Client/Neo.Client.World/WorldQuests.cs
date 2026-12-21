using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary><c>QuestObjectiveInfo.kind</c> — 서버 Neo.World.Quest.QuestObjectiveKinds 와 같다.</summary>
public static class WorldQuestObjectiveKinds
{
    /// <summary>몬스터 처치 (<c>target</c> = 몬스터 종류).</summary>
    public const byte Kill = 1;

    /// <summary>아이템 모으기 (<c>target</c> = 아이템 ID, 반납할 때 낸다).</summary>
    public const byte Collect = 2;

    /// <summary>NPC 와 대화 (<c>target</c> = NPC ID).</summary>
    public const byte Talk = 3;
}

/// <summary><c>QuestEntry.state</c> · <c>QuestUpdated.state</c> — 서버 Neo.World.Quest.QuestStates 와 같다.</summary>
public static class WorldQuestStates
{
    public const byte None = 0;
    public const byte Active = 1;

    /// <summary>목표를 다 채웠다 — 반납 NPC 에게.</summary>
    public const byte Ready = 2;

    public const byte Completed = 3;
}

/// <summary><c>QuestResult.action</c> — 서버 Neo.World.Quest.QuestActions 와 같다.</summary>
public static class WorldQuestActions
{
    public const byte Accept = 1;
    public const byte Abandon = 2;
    public const byte TurnIn = 3;
    public const byte Talk = 4;
}

/// <summary><c>QuestResult.code</c> — 서버 Neo.World.Quest.QuestResultCodes 와 같다.</summary>
public static class WorldQuestResultCodes
{
    public const byte Ok = 0;
    public const byte UnknownQuest = 1;
    public const byte UnknownNpc = 2;
    public const byte TooFar = 3;
    public const byte LevelTooLow = 4;
    public const byte Prerequisite = 5;
    public const byte AlreadyActive = 6;
    public const byte AlreadyCompleted = 7;
    public const byte NotActive = 8;
    public const byte NotReady = 9;
    public const byte LogFull = 10;
    public const byte BagFull = 11;
    public const byte Loading = 12;
    public const byte Failed = 13;

    /// <summary>이 서버는 퀘스트를 하지 않는다.</summary>
    public const byte Unavailable = 14;

    public const byte NotOwned = 15;

    /// <summary>같은 퀘스트를 반납하는 중이다.</summary>
    public const byte Busy = 16;
}

/// <summary>퀘스트 정의 하나 (<c>QuestCatalog</c> 를 퀘스트별로 묶은 것).</summary>
public sealed class WorldQuestDefinition
{
    internal WorldQuestDefinition(QuestInfo info) => Info = info;

    public QuestInfo Info { get; }

    public ushort Id => Info.Id;

    public string Name => Info.Name;

    /// <summary>목표 (index 순서 — <see cref="WorldQuestProgress"/> 의 수와 같은 순서).</summary>
    public List<QuestObjectiveInfo> Objectives { get; } = new();

    public List<QuestRewardInfo> Rewards { get; } = new();
}

/// <summary>진행 중인 퀘스트 하나.</summary>
public readonly struct WorldQuestProgress
{
    public WorldQuestProgress(ushort id, byte state, ushort p0, ushort p1, ushort p2, ushort p3)
    {
        Id = id;
        State = state;
        P0 = p0;
        P1 = p1;
        P2 = p2;
        P3 = p3;
    }

    public ushort Id { get; }

    /// <summary><see cref="WorldQuestStates"/> (Active · Ready).</summary>
    public byte State { get; }

    public ushort P0 { get; }

    public ushort P1 { get; }

    public ushort P2 { get; }

    public ushort P3 { get; }

    public bool IsReady => State == WorldQuestStates.Ready;

    /// <summary>목표 <paramref name="index"/>(0~3)의 진행 수.</summary>
    public int Count(int index) => index switch { 0 => P0, 1 => P1, 2 => P2, 3 => P3, _ => 0 };
}

/// <summary>
/// 내 퀘스트 (<see cref="WorldConnection.Quests"/>, 메인 스레드에서 채운다): 정의 전체(<c>QuestCatalog</c> — 입장 때 한 번) · 진행 중 · 끝낸 횟수 · NPC.
/// 진행은 서버가 보낸다 (처치 · 드롭 · 대화 · 거래) — 클라이언트는 <see cref="WorldConnection.TalkToNpc"/> · 받기 · 버리기 · 반납만 보낸다.
/// </summary>
public sealed class WorldQuests
{
    private readonly Dictionary<ushort, WorldQuestDefinition> _definitions = new();
    private readonly List<QuestNpcInfo> _npcs = new();
    private readonly Dictionary<ushort, WorldQuestProgress> _active = new();
    private readonly Dictionary<ushort, int> _completed = new();

    /// <summary>퀘스트 정의 (ID → 정의).</summary>
    public IReadOnlyDictionary<ushort, WorldQuestDefinition> Definitions => _definitions;

    /// <summary>퀘스트 NPC (모든 맵 — <see cref="NpcsOn"/>).</summary>
    public IReadOnlyList<QuestNpcInfo> Npcs => _npcs;

    /// <summary>진행 중 (ID → 진행).</summary>
    public IReadOnlyDictionary<ushort, WorldQuestProgress> Active => _active;

    /// <summary>끝낸 횟수 (ID → 횟수).</summary>
    public IReadOnlyDictionary<ushort, int> Completed => _completed;

    /// <summary>마지막으로 연 NPC 대화 (<c>QuestTalk</c> 의 답, 없으면 null).</summary>
    public QuestDialog? Dialog { get; private set; }

    /// <summary>정의 · NPC 가 왔다 (입장 · 재접속).</summary>
    public event Action? CatalogChanged;

    /// <summary>진행 중 · 끝낸 것이 바뀌었다 (목록 전체 · 하나).</summary>
    public event Action? Changed;

    /// <summary>퀘스트 하나의 진행이 바뀌었다 (<see cref="WorldQuestStates"/>).</summary>
    public event Action<QuestUpdated>? Updated;

    /// <summary>NPC 대화가 열렸다 — 받을 수 있는 것 · 반납할 수 있는 것.</summary>
    public event Action<QuestDialog>? DialogOpened;

    /// <summary>요청 결과 (<see cref="WorldQuestActions"/> · <see cref="WorldQuestResultCodes"/>).</summary>
    public event Action<QuestResult>? Result;

    /// <summary>반납했다 — 받은 경험치 · 골드 · 아이템 (가방 · 레벨은 <see cref="WorldConnection.Combat"/> 로 따로 온다).</summary>
    public event Action<QuestCompleted>? QuestCompleted;

    public WorldQuestDefinition? Find(ushort questId) => _definitions.TryGetValue(questId, out var quest) ? quest : null;

    public QuestNpcInfo? FindNpc(ushort npcId)
    {
        foreach (var npc in _npcs)
        {
            if (npc.Id == npcId)
            {
                return npc;
            }
        }

        return null;
    }

    /// <summary>그 맵의 NPC (그릴 것).</summary>
    public IEnumerable<QuestNpcInfo> NpcsOn(ushort mapId)
    {
        foreach (var npc in _npcs)
        {
            if (npc.MapId == mapId)
            {
                yield return npc;
            }
        }
    }

    /// <summary><see cref="WorldQuestStates"/> — 끝냈고 진행 중이 아니면 Completed, 모르면 None.</summary>
    public byte StateOf(ushort questId)
        => _active.TryGetValue(questId, out var progress) ? progress.State
            : _completed.ContainsKey(questId) ? WorldQuestStates.Completed
            : WorldQuestStates.None;

    public int TimesCompleted(ushort questId) => _completed.TryGetValue(questId, out var times) ? times : 0;

    internal void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case QuestCatalog catalog:
                _definitions.Clear();
                foreach (var info in catalog.Quests)
                {
                    _definitions[info.Id] = new WorldQuestDefinition(info);
                }

                foreach (var objective in catalog.Objectives)
                {
                    Find(objective.QuestId)?.Objectives.Add(objective);
                }

                foreach (var reward in catalog.Rewards)
                {
                    Find(reward.QuestId)?.Rewards.Add(reward);
                }

                foreach (var quest in _definitions.Values)
                {
                    quest.Objectives.Sort((a, b) => a.Index.CompareTo(b.Index));
                }

                _npcs.Clear();
                _npcs.AddRange(catalog.Npcs);
                CatalogChanged?.Invoke();
                break;
            case QuestLog log:
                _active.Clear();
                _completed.Clear();
                foreach (var entry in log.Active)
                {
                    _active[entry.Id] = new WorldQuestProgress(entry.Id, entry.State, entry.P0, entry.P1, entry.P2, entry.P3);
                }

                foreach (var done in log.Completed)
                {
                    _completed[done.Id] = done.Times;
                }

                Changed?.Invoke();
                break;
            case QuestUpdated updated:
                switch (updated.State)
                {
                    case WorldQuestStates.None:
                        _active.Remove(updated.Id);
                        break;
                    case WorldQuestStates.Completed:
                        _active.Remove(updated.Id);
                        _completed[updated.Id] = TimesCompleted(updated.Id) + 1;
                        break;
                    default:
                        _active[updated.Id] = new WorldQuestProgress(updated.Id, updated.State, updated.P0, updated.P1, updated.P2, updated.P3);
                        break;
                }

                Updated?.Invoke(updated);
                Changed?.Invoke();
                break;
            case QuestDialog dialog:
                Dialog = dialog;
                DialogOpened?.Invoke(dialog);
                break;
            case QuestResult result:
                Result?.Invoke(result);
                break;
            case QuestCompleted completed:
                QuestCompleted?.Invoke(completed);
                break;
        }
    }

    /// <summary>대화 창을 닫는다 (클라이언트 쪽 상태만).</summary>
    public void CloseDialog() => Dialog = null;
}
