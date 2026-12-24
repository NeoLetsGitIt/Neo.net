using System;
using System.Collections.Generic;
using System.Linq;
using Neo.World.Protocol;

namespace Neo.Client.World;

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

    /// <summary>받을 메시지를 연결한다 (<see cref="WorldConnection"/> 이 만들 때).</summary>
    internal void Attach(WorldConnection connection)
    {
        connection.Route<MailCatalog>(Handle);
        connection.Route<MailList>(Handle);
        connection.Route<MailContent>(Handle);
        connection.Route<MailArrived>(Handle);
        connection.Route<MailResult>(Handle);
    }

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

/// <summary>우편 요청 — <c>connection.OpenMail(...)</c> 처럼 부른다. 답은 <see cref="WorldConnection.Mail"/> 의 이벤트로 온다.</summary>
public static class WorldMailboxRequests
{
    /// <summary>받은 우편 목록을 달라 → <see cref="WorldMailbox.Changed"/>.</summary>
    public static bool RequestMail(this WorldConnection connection) => connection.Send(new MailListRequest());

    /// <summary>우편을 읽는다 (읽음 표시) → <see cref="WorldMailbox.Opened"/>.</summary>
    public static bool OpenMail(this WorldConnection connection, string mailId) => connection.Send(new MailOpen { MailId = mailId });

    /// <summary>
    /// 캐릭터 이름으로 우편을 보낸다 (접속하지 않은 캐릭터도). 첨부 · 우편값은 바로 빠진다 — 모두 되거나 하나도 안 된다.
    /// 거래할 수 없는 아이템은 안 되고, 계정 귀속은 같은 계정의 캐릭터에게만. 결과는 <see cref="WorldMailbox.Result"/> (Send).
    /// </summary>
    public static bool SendMail(this WorldConnection connection, string characterName, string subject, string body = "", uint gold = 0, IEnumerable<KeyValuePair<ushort, uint>>? items = null)
    {
        var send = new MailSend { To = characterName, Subject = subject, Body = body, Gold = gold };
        WorldStacks.Add(send.Items, items);
        return connection.Send(send);
    }

    /// <summary>첨부를 모두 받는다 (가방 칸이 있어야). 결과는 <see cref="WorldMailbox.Result"/> (Claim).</summary>
    public static bool ClaimMail(this WorldConnection connection, string mailId) => connection.Send(new MailClaim { MailId = mailId });

    /// <summary>우편을 지운다 (받지 않은 첨부가 있으면 거절된다).</summary>
    public static bool DeleteMail(this WorldConnection connection, string mailId) => connection.Send(new MailDelete { MailId = mailId });
}
