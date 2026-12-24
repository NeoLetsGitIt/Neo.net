using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

internal static class WorldStacks
{
    /// <summary>아이템 ID → 수를 패킷 목록으로 (거래 · 창고 · 우편).</summary>
    public static void Add(List<ItemStack> stacks, IEnumerable<KeyValuePair<ushort, uint>>? items)
    {
        if (items is null)
        {
            return;
        }

        foreach (var item in items)
        {
            stacks.Add(new ItemStack { ItemId = item.Key, Count = item.Value });
        }
    }
}
