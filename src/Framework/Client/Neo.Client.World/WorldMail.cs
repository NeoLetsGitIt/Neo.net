using System;
using System.Collections.Generic;
using System.Linq;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>우편 종류 (MailInfo.kind) — 서버 Neo.World.Mail.MailKinds 와 같다.</summary>
public static class WorldMailKinds
{
    public const byte Player = 1;
    public const byte System = 2;

    /// <summary>경매: 낙찰 · 즉시 구매한 물건.</summary>
    public const byte AuctionWon = 3;

    /// <summary>경매: 판매 대금 (수수료를 뺀).</summary>
    public const byte AuctionSold = 4;

    /// <summary>경매: 더 높은 입찰에 밀려 돌아온 골드.</summary>
    public const byte AuctionOutbid = 5;

    /// <summary>경매: 입찰 없이 끝나 돌아온 물건.</summary>
    public const byte AuctionExpired = 6;

    /// <summary>경매: 거둬들인 물건.</summary>
    public const byte AuctionCancelled = 7;

    /// <summary>받지 않아 보낸 사람에게 돌아온 우편.</summary>
    public const byte Returned = 8;
}

/// <summary>MailResult.action — 서버 Neo.World.Mail.MailActions 와 같다.</summary>
public static class WorldMailActions
{
    public const byte Send = 1;
    public const byte List = 2;
    public const byte Open = 3;
    public const byte Claim = 4;
    public const byte Delete = 5;
}

/// <summary>MailResult.code — 서버 Neo.World.Mail.MailResultCodes 와 같다.</summary>
public static class WorldMailResultCodes
{
    public const byte Ok = 0;

    /// <summary>이 서버는 우편을 쓰지 않는다 (저장 · 원장 · 우편 저장소 없음).</summary>
    public const byte Unavailable = 1;

    /// <summary>모르는 우편 · 모르는 아이템.</summary>
    public const byte NotFound = 2;

    /// <summary>우편함과 멀다.</summary>
    public const byte TooFar = 3;

    /// <summary>제목이 비었거나 제목 · 본문이 너무 길다.</summary>
    public const byte InvalidText = 4;

    /// <summary>0개 · 같은 아이템 두 번 · 너무 많은 종류.</summary>
    public const byte InvalidAmount = 5;

    /// <summary>골드(우편값 포함) · 아이템이 모자란다.</summary>
    public const byte NotOwned = 6;

    /// <summary>우편으로 보낼 수 없는 아이템 (거래 불가 · 귀속 — 계정 귀속은 같은 계정의 캐릭터에게만).</summary>
    public const byte NotSendable = 7;

    /// <summary>받는 사람의 우편함이 가득 찼다.</summary>
    public const byte MailboxFull = 8;

    /// <summary>가방 칸이 모자란다.</summary>
    public const byte BagFull = 9;

    /// <summary>앞 요청이 많이 밀렸다 · 원장이 바쁘다 — 다시.</summary>
    public const byte Busy = 10;

    /// <summary>가방(원장)을 아직 읽는 중.</summary>
    public const byte Loading = 11;

    /// <summary>거래 중에는 첨부를 보낼 수 없다.</summary>
    public const byte InTrade = 12;

    /// <summary>자기에게는 보낼 수 없다.</summary>
    public const byte Self = 13;

    /// <summary>받을 첨부가 없다 (이미 받았다).</summary>
    public const byte NothingToClaim = 14;

    /// <summary>받지 않은 첨부가 있어 지울 수 없다.</summary>
    public const byte HasAttachments = 15;

    /// <summary>채팅 필터가 막았다.</summary>
    public const byte Blocked = 16;

    /// <summary>1분에 보낼 수 있는 수를 넘었다.</summary>
    public const byte RateLimited = 17;

    /// <summary>그 이름의 캐릭터가 없다.</summary>
    public const byte RecipientNotFound = 18;
}

/// <summary>
/// 내 우편 (<see cref="WorldConnection.Mail"/>, 메인 스레드에서 채운다): 우편함 자리 · 우편값, 읽지 않은 수, 받아 온 목록.
/// 목록은 <see cref="WorldConnection.RequestMail"/> 로 받는다 — 새 우편이 오면 <see cref="Arrived"/> 만 온다 (다시 받을지는 화면이 정한다).
/// </summary>
public sealed class WorldMailbox
{
    private readonly List<QuestNpcInfo> _npcs = new();
    private readonly List<MailInfo> _mails = new();
    private readonly List<List<ItemStack>> _items = new();

    /// <summary>이 서버가 우편을 쓴다 (입장 때 안내가 왔다).</summary>
    public bool Available { get; private set; }

    /// <summary>우편함 (모든 맵). 비면 어디서나 쓴다.</summary>
    public IReadOnlyList<QuestNpcInfo> Npcs => _npcs;

    /// <summary>한 통을 보내는 값 (골드, 돌려받지 않는다).</summary>
    public uint Postage { get; private set; }

    /// <summary>한 통에 붙일 수 있는 아이템 종류 수.</summary>
    public int MaxItems { get; private set; }

    /// <summary>읽지 않은 우편 수.</summary>
    public int Unread { get; private set; }

    /// <summary>받은 우편 전체 수 (<see cref="Mails"/> 는 새것부터 일부일 수 있다).</summary>
    public int Total { get; private set; }

    /// <summary>받아 온 목록 (새것부터).</summary>
    public IReadOnlyList<MailInfo> Mails => _mails;

    public bool TryGet(string mailId, out MailInfo mail)
    {
        var index = _mails.FindIndex(m => m.Id == mailId);
        mail = index >= 0 ? _mails[index] : default;
        return index >= 0;
    }

    /// <summary>그 우편의 첨부 아이템 (받은 뒤에도 기록으로 남는다 — 받을 수 있는지는 <c>Claimable</c>).</summary>
    public IReadOnlyList<ItemStack> ItemsOf(string mailId)
    {
        var index = _mails.FindIndex(m => m.Id == mailId);
        return index >= 0 ? _items[index] : Array.Empty<ItemStack>();
    }

    /// <summary>입장 때 우편 안내가 왔다 (읽지 않은 수 포함).</summary>
    public event Action? CatalogChanged;

    /// <summary>목록이 바뀌었다 (받아 옴 · 읽음 · 받음 · 지움).</summary>
    public event Action? Changed;

    /// <summary>새 우편이 왔다 (읽지 않은 수).</summary>
    public event Action<int>? Arrived;

    /// <summary>우편 본문 (<see cref="WorldConnection.OpenMail"/> 의 답).</summary>
    public event Action<MailContent>? Opened;

    /// <summary>요청 결과 (<see cref="WorldMailActions"/> · <see cref="WorldMailResultCodes"/>).</summary>
    public event Action<MailResult>? Result;

    internal void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case MailCatalog catalog:
                Available = true;
                _npcs.Clear();
                _npcs.AddRange(catalog.Npcs);
                Postage = catalog.Postage;
                MaxItems = catalog.MaxItems;
                Unread = catalog.Unread;
                CatalogChanged?.Invoke();
                break;
            case MailList list:
                _mails.Clear();
                _mails.AddRange(list.Mails);
                _items.Clear();
                _items.AddRange(list.Mails.Select(_ => new List<ItemStack>()));
                foreach (var item in list.Items)
                {
                    if (item.Mail < _items.Count)
                    {
                        _items[item.Mail].Add(new ItemStack { ItemId = item.ItemId, Count = item.Count });
                    }
                }

                Total = list.Total;
                Unread = list.Unread;
                Changed?.Invoke();
                break;
            case MailContent content:
                MarkRead(content.MailId, claimed: false);
                Opened?.Invoke(content);
                break;
            case MailArrived arrived:
                Unread = arrived.Unread;
                Arrived?.Invoke(arrived.Unread);
                break;
            case MailResult result:
                if (result.Code == WorldMailResultCodes.Ok && result.Action == WorldMailActions.Claim)
                {
                    MarkRead(result.MailId, claimed: true);
                }
                else if (result.Code == WorldMailResultCodes.Ok && result.Action == WorldMailActions.Delete)
                {
                    Remove(result.MailId);
                }

                Result?.Invoke(result);
                break;
        }
    }

    private void MarkRead(string mailId, bool claimed)
    {
        var index = _mails.FindIndex(m => m.Id == mailId);
        if (index < 0)
        {
            return;
        }

        var mail = _mails[index];
        if (mail.Opened && !(claimed && mail.Claimable))
        {
            return;
        }

        if (!mail.Opened)
        {
            Unread = Math.Max(0, Unread - 1);
        }

        mail.Opened = true;
        mail.Claimable = mail.Claimable && !claimed;
        _mails[index] = mail;
        Changed?.Invoke();
    }

    private void Remove(string mailId)
    {
        var index = _mails.FindIndex(m => m.Id == mailId);
        if (index < 0)
        {
            return;
        }

        if (!_mails[index].Opened)
        {
            Unread = Math.Max(0, Unread - 1);
        }

        _mails.RemoveAt(index);
        _items.RemoveAt(index);
        Total = Math.Max(0, Total - 1);
        Changed?.Invoke();
    }
}
