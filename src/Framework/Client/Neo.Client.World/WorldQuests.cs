using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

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

    /// <summary>받을 메시지를 연결한다 (<see cref="WorldConnection"/> 이 만들 때).</summary>
    internal void Attach(WorldConnection connection)
    {
        connection.Route<QuestCatalog>(Handle);
        connection.Route<QuestLog>(Handle);
        connection.Route<QuestDialog>(Handle);
        connection.Route<QuestUpdated>(Handle);
        connection.Route<QuestResult>(Handle);
        connection.Route<QuestCompleted>(Handle);
    }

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

/// <summary>퀘스트 요청 — <c>connection.AcceptQuest(...)</c> 처럼 부른다. 답은 <see cref="WorldConnection.Quests"/> 의 이벤트로 온다.</summary>
public static class WorldQuestsRequests
{
    /// <summary>퀘스트 NPC 에게 말한다 (같은 맵 · 가까이): 대화 목표가 오르고 <see cref="WorldQuests.DialogOpened"/>(받을 수 있는 것 · 반납할 수 있는 것).</summary>
    public static bool TalkToNpc(this WorldConnection connection, ushort npcId) => connection.Send(new QuestTalk { NpcId = npcId });

    /// <summary>퀘스트를 받는다 (주는 NPC 근처). 결과는 <see cref="WorldQuests.Result"/> (Accept).</summary>
    public static bool AcceptQuest(this WorldConnection connection, ushort questId) => connection.Send(new QuestAccept { QuestId = questId });

    /// <summary>진행 중인 퀘스트를 버린다 (진행이 사라진다).</summary>
    public static bool AbandonQuest(this WorldConnection connection, ushort questId) => connection.Send(new QuestAbandon { QuestId = questId });

    /// <summary>반납한다 (반납 NPC 근처, 목표를 다 채웠을 때) — 모은 아이템을 내고 보상을 받는다 (<see cref="WorldQuests.QuestCompleted"/>).</summary>
    public static bool TurnInQuest(this WorldConnection connection, ushort questId) => connection.Send(new QuestTurnIn { QuestId = questId });
}
