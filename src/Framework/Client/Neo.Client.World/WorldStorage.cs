using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary><c>StorageResult.action</c> — 서버 Neo.World.Storage.StorageActions 와 같다.</summary>
public static class WorldStorageActions
{
    public const byte Open = 1;
    public const byte Deposit = 2;
    public const byte Withdraw = 3;
}

/// <summary><c>StorageResult.code</c> — 서버 Neo.World.Storage.StorageResultCodes 와 같다.</summary>
public static class WorldStorageResultCodes
{
    public const byte Ok = 0;
    public const byte Unavailable = 1;
    public const byte NotFound = 2;
    public const byte TooFar = 3;
    public const byte NotOpen = 4;
    public const byte InvalidAmount = 5;
    public const byte NotOwned = 6;

    /// <summary>캐릭터 귀속 아이템은 창고에 넣을 수 없다 (<c>itemId</c> 가 그 아이템).</summary>
    public const byte CharacterBound = 7;

    public const byte StorageFull = 8;
    public const byte BagFull = 9;
    public const byte Busy = 10;
    public const byte Loading = 11;
    public const byte InTrade = 12;
}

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
