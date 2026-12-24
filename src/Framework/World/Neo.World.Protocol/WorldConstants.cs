namespace Neo.World.Protocol;

// 값은 model/world/protocol.json 의 constants 에서 만든다 (Generated/WorldMessages.g.cs) — 여기는 그 위의 도우미만.

public static partial class GuildRanks
{
    public static bool IsValid(byte rank) => rank is Master or Officer or Member;
}

public static partial class PartyLootRules
{
    public static bool IsValid(byte rule) => rule is FreeForAll or RoundRobin;
}

public static partial class EquipSlots
{
    /// <summary>캐릭터 진행 <c>Equipped</c> 의 키. 모르는 칸이면 null.</summary>
    public static string? Name(byte slot) => slot switch
    {
        Weapon => "weapon",
        Armor => "armor",
        Accessory => "accessory",
        _ => null,
    };

    public static byte Of(string name) => name switch
    {
        "weapon" => Weapon,
        "armor" => Armor,
        "accessory" => Accessory,
        _ => None,
    };
}
