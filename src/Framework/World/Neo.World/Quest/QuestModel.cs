using Neo.World.Protocol;

namespace Neo.World.Quest;

/// <summary>
/// 퀘스트 설정 (<c>Neo:World:Quests</c>, M8) — 데이터로 정의한다: NPC(맵 · 위치), 퀘스트(주는 · 반납 NPC, 레벨, 선행 퀘스트, 목표 최대 4개, 보상).
/// 진행은 캐릭터 진행(<c>CharacterProgress.ActiveQuests</c> · 끝낸 횟수 <c>Quests</c>)에 저장, 보상 골드 · 아이템은 원장.
/// </summary>
public sealed class WorldQuestOptions
{
    public const int MaxObjectives = 4;

    /// <summary>퀘스트 NPC.</summary>
    public List<QuestNpcDefinition> Npcs { get; set; } = [];

    public List<QuestDefinition> Quests { get; set; } = [];

    /// <summary>NPC 와 말하기 · 받기 · 반납할 수 있는 거리 (m).</summary>
    public float TalkRange { get; set; } = 5;

    /// <summary>한 번에 진행할 수 있는 퀘스트 수.</summary>
    public int MaxActive { get; set; } = 10;

    public QuestDefinition? Find(ushort id) => Quests.Find(q => q.Id == id);

    public QuestNpcDefinition? FindNpc(ushort id) => Npcs.Find(n => n.Id == id);

    internal void Validate(Zones.WorldCombatOptions combat)
    {
        if (TalkRange <= 0 || MaxActive is < 1 or > 100)
        {
            throw new InvalidOperationException("Neo:World:Quests 를 확인하세요: TalkRange > 0, MaxActive 1~100.");
        }

        var npcs = new HashSet<ushort>();
        foreach (var npc in Npcs)
        {
            if (npc.Id == 0 || !npcs.Add(npc.Id))
            {
                throw new InvalidOperationException($"Neo:World:Quests:Npcs — NPC ID {npc.Id} 가 0 이거나 겹칩니다.");
            }
        }

        var ids = new HashSet<ushort>();
        foreach (var quest in Quests)
        {
            string Where() => $"Neo:World:Quests 의 퀘스트 {quest.Id}";
            if (quest.Id == 0 || !ids.Add(quest.Id))
            {
                throw new InvalidOperationException($"{Where()}: ID 가 0 이거나 겹칩니다.");
            }

            if (!npcs.Contains(quest.Giver) || (quest.TurnIn != 0 && !npcs.Contains(quest.TurnIn)))
            {
                throw new InvalidOperationException($"{Where()}: Giver · TurnIn 이 Npcs 에 없습니다.");
            }

            if (quest.Objectives.Count is < 1 or > MaxObjectives)
            {
                throw new InvalidOperationException($"{Where()}: 목표는 1~{MaxObjectives}개여야 합니다.");
            }

            foreach (var objective in quest.Objectives)
            {
                var ok = objective.Count is >= 1 and <= ushort.MaxValue && objective.Kind switch
                {
                    QuestObjectiveKinds.Kill => combat.Monsters.Exists(m => m.Id == objective.Target),
                    QuestObjectiveKinds.Collect => combat.FindItem(objective.Target) is not null,
                    QuestObjectiveKinds.Talk => npcs.Contains(objective.Target),
                    _ => false,
                };
                if (!ok)
                {
                    throw new InvalidOperationException($"{Where()}: 목표(종류 {objective.Kind}, 대상 {objective.Target}, 수 {objective.Count})를 확인하세요 — 몬스터 · 아이템 · NPC 가 정의돼 있어야 합니다.");
                }
            }

            if (quest.Reward.Exp < 0 || quest.Reward.Gold < 0 || quest.Reward.Items.Exists(i => i.Count < 1 || combat.FindItem(i.Item) is null))
            {
                throw new InvalidOperationException($"{Where()}: 보상(경험치 · 골드 ≥ 0, 아이템은 정의가 있고 1개 이상)을 확인하세요.");
            }
        }

        foreach (var quest in Quests)
        {
            if (quest.Requires.Exists(r => !ids.Contains(r) || r == quest.Id))
            {
                throw new InvalidOperationException($"Neo:World:Quests 의 퀘스트 {quest.Id}: Requires 에 없는 퀘스트(또는 자기 자신)가 있습니다.");
            }
        }
    }
}

/// <summary>퀘스트 NPC — 맵 위의 한 자리 (엔터티가 아니다: 클라이언트가 <c>QuestCatalog</c> 로 그린다).</summary>
public sealed class QuestNpcDefinition
{
    public ushort Id { get; set; }

    public string Name { get; set; } = "";

    public ushort MapId { get; set; }

    public float X { get; set; }

    public float Z { get; set; }
}

public sealed class QuestDefinition
{
    public ushort Id { get; set; }

    public string Name { get; set; } = "";

    /// <summary>주는 NPC.</summary>
    public ushort Giver { get; set; }

    /// <summary>반납 NPC (0 = 주는 NPC).</summary>
    public ushort TurnIn { get; set; }

    public int MinLevel { get; set; } = 1;

    /// <summary>먼저 끝내야 하는 퀘스트.</summary>
    public List<ushort> Requires { get; set; } = [];

    /// <summary>끝낸 뒤 다시 받을 수 있다.</summary>
    public bool Repeatable { get; set; }

    /// <summary>목표 (1~4개, 순서 = <c>QuestEntry.p0..p3</c>).</summary>
    public List<QuestObjective> Objectives { get; set; } = [];

    public QuestReward Reward { get; set; } = new();

    public ushort ResolvedTurnIn => TurnIn == 0 ? Giver : TurnIn;
}

public sealed class QuestObjective
{
    /// <summary><see cref="QuestObjectiveKinds"/>.</summary>
    public byte Kind { get; set; }

    /// <summary>몬스터 종류 ID(처치) · 아이템 ID(모으기 — 반납할 때 낸다) · NPC ID(대화).</summary>
    public ushort Target { get; set; }

    public int Count { get; set; } = 1;
}

public sealed class QuestReward
{
    public int Exp { get; set; }

    public long Gold { get; set; }

    public List<QuestRewardItem> Items { get; set; } = [];
}

public sealed class QuestRewardItem
{
    public ushort Item { get; set; }

    public int Count { get; set; } = 1;
}
