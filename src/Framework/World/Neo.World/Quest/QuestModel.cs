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

/// <summary><c>QuestObjectiveInfo.kind</c>.</summary>
public static class QuestObjectiveKinds
{
    /// <summary>몬스터 처치 — 잡은 사람 · 경험치를 나눈 근처 파티원.</summary>
    public const byte Kill = 1;

    /// <summary>아이템 모으기 — 가방(원장)에 있는 수, 반납할 때 낸다.</summary>
    public const byte Collect = 2;

    /// <summary>NPC 와 대화 (<c>QuestTalk</c>).</summary>
    public const byte Talk = 3;
}

/// <summary><c>QuestEntry.state</c> · <c>QuestUpdated.state</c>.</summary>
public static class QuestStates
{
    /// <summary>진행 중이 아니다 (버렸다).</summary>
    public const byte None = 0;

    public const byte Active = 1;

    /// <summary>목표를 다 채웠다 — 반납할 수 있다.</summary>
    public const byte Ready = 2;

    public const byte Completed = 3;
}

/// <summary><c>QuestResult.action</c>.</summary>
public static class QuestActions
{
    public const byte Accept = 1;
    public const byte Abandon = 2;
    public const byte TurnIn = 3;
    public const byte Talk = 4;
}

/// <summary><c>QuestResult.code</c>.</summary>
public static class QuestResultCodes
{
    public const byte Ok = 0;

    public const byte UnknownQuest = 1;

    public const byte UnknownNpc = 2;

    /// <summary>NPC 와 같은 맵 · <see cref="WorldQuestOptions.TalkRange"/> 안이 아니다.</summary>
    public const byte TooFar = 3;

    public const byte LevelTooLow = 4;

    /// <summary>선행 퀘스트를 끝내지 않았다.</summary>
    public const byte Prerequisite = 5;

    public const byte AlreadyActive = 6;

    /// <summary>이미 끝냈다 (반복할 수 없는 퀘스트).</summary>
    public const byte AlreadyCompleted = 7;

    public const byte NotActive = 8;

    /// <summary>목표를 다 채우지 않았다.</summary>
    public const byte NotReady = 9;

    /// <summary>진행 중인 퀘스트가 <see cref="WorldQuestOptions.MaxActive"/> 개다.</summary>
    public const byte LogFull = 10;

    /// <summary>보상 아이템을 받을 가방 칸이 없다.</summary>
    public const byte BagFull = 11;

    /// <summary>캐릭터 · 가방을 아직 읽는 중.</summary>
    public const byte Loading = 12;

    /// <summary>원장이 받지 않았다 — 다시.</summary>
    public const byte Failed = 13;

    /// <summary>이 존 서버는 퀘스트를 하지 않는다 (저장 · 원장을 끔).</summary>
    public const byte Unavailable = 14;

    /// <summary>낼 아이템이 모자란다 (거래 창에 올린 것은 빼고 센다).</summary>
    public const byte NotOwned = 15;

    /// <summary>이 퀘스트를 반납하는 중이다.</summary>
    public const byte Busy = 16;
}
