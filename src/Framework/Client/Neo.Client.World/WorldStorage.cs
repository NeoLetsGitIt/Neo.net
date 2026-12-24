using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>
/// 계정 창고 (<see cref="WorldConnection.Storage"/>, 메인 스레드에서 채운다): 창고 NPC · 칸, 열어 둔 창고의 내용 (같은 계정의 캐릭터 모두가 함께 쓴다).
/// 입장 · 재접속 · 존 이동 뒤에는 닫힌다 (서버도 닫는다 — 다시 연다).
/// </summary>
public sealed class WorldStorage
{
    private readonly List<QuestNpcInfo> _npcs = new();
    private readonly Dictionary<ushort, uint> _items = new();

    /// <summary>창고 NPC (모든 맵 — 지금 맵의 것은 <c>MapId</c> 로 고른다).</summary>
    public IReadOnlyList<QuestNpcInfo> Npcs => _npcs;

    /// <summary>창고 칸 (아이템 종류 수, 0 = 제한 없음).</summary>
    public int Slots { get; private set; }

    /// <summary>열어 둔 창고의 NPC (닫혀 있으면 0).</summary>
    public ushort OpenNpcId { get; private set; }

    public bool IsOpen => OpenNpcId != 0;

    /// <summary>창고 골드 (열었을 때 · 바뀐 뒤의 값).</summary>
    public uint Gold { get; private set; }

    /// <summary>창고 아이템 (아이템 ID → 개수).</summary>
    public IReadOnlyDictionary<ushort, uint> Items => _items;

    public uint CountOf(ushort itemId) => _items.TryGetValue(itemId, out var count) ? count : 0;

    /// <summary>창고 NPC 목록이 왔다.</summary>
    public event Action? CatalogChanged;

    /// <summary>창고를 열었다 · 내용이 바뀌었다.</summary>
    public event Action? Changed;

    /// <summary>요청 결과 (<see cref="WorldStorageActions"/> · <see cref="WorldStorageResultCodes"/>).</summary>
    public event Action<StorageResult>? Result;

    /// <summary>받을 메시지를 연결한다 (<see cref="WorldConnection"/> 이 만들 때).</summary>
    internal void Attach(WorldConnection connection)
    {
        connection.Route<StorageCatalog>(Handle);
        connection.Route<StorageContents>(Handle);
        connection.Route<StorageResult>(Handle);
    }

    internal void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case StorageCatalog catalog:
                _npcs.Clear();
                _npcs.AddRange(catalog.Npcs);
                Slots = catalog.Slots;
                Close();
                CatalogChanged?.Invoke();
                break;
            case StorageContents contents:
                OpenNpcId = contents.NpcId;
                Gold = contents.Gold;
                Slots = contents.Slots;
                _items.Clear();
                foreach (var item in contents.Items)
                {
                    _items[item.ItemId] = item.Count;
                }

                Changed?.Invoke();
                break;
            case StorageResult result:
                if (result.Code == WorldStorageResultCodes.TooFar && result.Action != WorldStorageActions.Open)
                {
                    Close(); // 멀어져 서버가 닫았다
                }

                Result?.Invoke(result);
                break;
        }
    }

    internal void Reset() => Close();

    private void Close()
    {
        OpenNpcId = 0;
        Gold = 0;
        _items.Clear();
    }
}

/// <summary>계정 창고 요청 — <c>connection.DepositToStorage(...)</c> 처럼 부른다. 답은 <see cref="WorldConnection.Storage"/> 의 이벤트로 온다.</summary>
public static class WorldStorageRequests
{
    /// <summary>창고 NPC 근처에서 계정 창고를 연다 → <see cref="WorldStorage.Changed"/>.</summary>
    public static bool OpenStorage(this WorldConnection connection, ushort npcId) => connection.Send(new StorageOpen { NpcId = npcId });

    /// <summary>가방에서 계정 창고로 넣는다 (골드 · 아이템 여럿을 한 번에 — 모두 되거나 하나도 안 된다). 캐릭터 귀속 아이템은 안 된다.</summary>
    public static bool DepositToStorage(this WorldConnection connection, uint gold, IEnumerable<KeyValuePair<ushort, uint>>? items = null)
    {
        var deposit = new StorageDeposit { Gold = gold };
        WorldStacks.Add(deposit.Items, items);
        return connection.Send(deposit);
    }

    /// <summary>계정 창고에서 가방으로 꺼낸다.</summary>
    public static bool WithdrawFromStorage(this WorldConnection connection, uint gold, IEnumerable<KeyValuePair<ushort, uint>>? items = null)
    {
        var withdraw = new StorageWithdraw { Gold = gold };
        WorldStacks.Add(withdraw.Items, items);
        return connection.Send(withdraw);
    }
}
