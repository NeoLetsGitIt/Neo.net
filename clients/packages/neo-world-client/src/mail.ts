/**
 * 우편 (C# Neo.Client.World WorldMailbox 와 같다): 우편함 자리 · 우편값, 읽지 않은 수, 받아 온 목록.
 * 목록은 requestMail() 로 받는다 — 새 우편이 오면 arrived 만 온다 (다시 받을지는 화면이 정한다).
 */
import type {
  ItemStack,
  MailArrived,
  MailCatalog,
  MailContent,
  MailInfo,
  MailList,
  MailResult,
  QuestNpcInfo,
} from "@neo/world-protocol";
import { Signal } from "./combat";

/** 우편 종류 (MailInfo.kind) — 서버 MailKinds 와 같다. */
export const WorldMailKinds = {
  player: 1,
  system: 2,
  /** 경매: 낙찰 · 즉시 구매한 물건. */
  auctionWon: 3,
  /** 경매: 판매 대금 (수수료를 뺀). */
  auctionSold: 4,
  /** 경매: 더 높은 입찰에 밀려 돌아온 골드. */
  auctionOutbid: 5,
  /** 경매: 입찰 없이 끝나 돌아온 물건. */
  auctionExpired: 6,
  /** 경매: 거둬들인 물건. */
  auctionCancelled: 7,
  /** 받지 않아 보낸 사람에게 돌아온 우편. */
  returned: 8,
} as const;

/** MailResult.action — 서버 MailActions 와 같다. */
export const WorldMailActions = {
  send: 1,
  list: 2,
  open: 3,
  claim: 4,
  delete: 5,
} as const;

/** MailResult.code — 서버 MailResultCodes 와 같다. */
export const WorldMailResultCodes = {
  ok: 0,
  /** 이 서버는 우편을 쓰지 않는다 (저장 · 원장 · 우편 저장소 없음). */
  unavailable: 1,
  /** 모르는 우편 · 모르는 아이템. */
  notFound: 2,
  /** 우편함과 멀다. */
  tooFar: 3,
  /** 제목이 비었거나 제목 · 본문이 너무 길다. */
  invalidText: 4,
  /** 0개 · 같은 아이템 두 번 · 너무 많은 종류. */
  invalidAmount: 5,
  /** 골드(우편값 포함) · 아이템이 모자란다. */
  notOwned: 6,
  /** 우편으로 보낼 수 없는 아이템 (거래 불가 · 귀속 — 계정 귀속은 같은 계정의 캐릭터에게만). */
  notSendable: 7,
  /** 받는 사람의 우편함이 가득 찼다. */
  mailboxFull: 8,
  /** 가방 칸이 모자란다. */
  bagFull: 9,
  /** 앞 요청이 많이 밀렸다 · 원장이 바쁘다 — 다시. */
  busy: 10,
  /** 가방(원장)을 아직 읽는 중. */
  loading: 11,
  /** 거래 중에는 첨부를 보낼 수 없다. */
  inTrade: 12,
  /** 자기에게는 보낼 수 없다. */
  self: 13,
  /** 받을 첨부가 없다 (이미 받았다). */
  nothingToClaim: 14,
  /** 받지 않은 첨부가 있어 지울 수 없다. */
  hasAttachments: 15,
  /** 채팅 필터가 막았다. */
  blocked: 16,
  /** 1분에 보낼 수 있는 수를 넘었다. */
  rateLimited: 17,
  /** 그 이름의 캐릭터가 없다. */
  recipientNotFound: 18,
} as const;

/** 우편 한 통 + 첨부 아이템. */
export interface WorldMailEntry extends MailInfo {
  /** 첨부 아이템 (받은 뒤에도 기록으로 남는다 — 받을 수 있는지는 claimable). */
  items: ItemStack[];
}

export class WorldMailbox {
  /** 이 서버가 우편을 쓴다 (입장 때 안내가 왔다). */
  available = false;
  /** 우편함 (모든 맵). 비면 어디서나 쓴다. */
  npcs: QuestNpcInfo[] = [];
  /** 한 통을 보내는 값 (골드, 돌려받지 않는다). */
  postage = 0;
  /** 한 통에 붙일 수 있는 아이템 종류 수. */
  maxItems = 0;
  /** 읽지 않은 우편 수. */
  unread = 0;
  /** 받은 우편 전체 수 (mails 는 새것부터 일부일 수 있다). */
  total = 0;
  /** 받아 온 목록 (새것부터). */
  mails: WorldMailEntry[] = [];

  /** 입장 때 우편 안내가 왔다 (읽지 않은 수 포함). */
  readonly catalogChanged = new Signal<void>();
  /** 목록이 바뀌었다 (받아 옴 · 읽음 · 받음 · 지움). */
  readonly changed = new Signal<void>();
  /** 새 우편이 왔다 (읽지 않은 수). */
  readonly arrived = new Signal<number>();
  /** 우편 본문 (openMail 의 답). */
  readonly opened = new Signal<MailContent>();
  /** 요청 결과 (WorldMailActions · WorldMailResultCodes). */
  readonly result = new Signal<MailResult>();

  get(mailId: string): WorldMailEntry | undefined {
    return this.mails.find((m) => m.id === mailId);
  }

  /** @internal */
  catalog(catalog: MailCatalog): void {
    this.available = true;
    this.npcs = [...catalog.npcs];
    this.postage = catalog.postage;
    this.maxItems = catalog.maxItems;
    this.unread = catalog.unread;
    this.catalogChanged.emit();
  }

  /** @internal */
  list(list: MailList): void {
    this.mails = list.mails.map((mail, index) => ({
      ...mail,
      items: list.items
        .filter((i) => i.mail === index)
        .map(({ itemId, count }) => ({ itemId, count })),
    }));
    this.total = list.total;
    this.unread = list.unread;
    this.changed.emit();
  }

  /** @internal */
  content(content: MailContent): void {
    this.markRead(content.mailId, false);
    this.opened.emit(content);
  }

  /** @internal */
  handleArrived(arrived: MailArrived): void {
    this.unread = arrived.unread;
    this.arrived.emit(arrived.unread);
  }

  /** @internal */
  handleResult(result: MailResult): void {
    if (result.code === WorldMailResultCodes.ok) {
      if (result.action === WorldMailActions.claim) this.markRead(result.mailId, true);
      else if (result.action === WorldMailActions.delete) this.remove(result.mailId);
    }
    this.result.emit(result);
  }

  private markRead(mailId: string, claimed: boolean): void {
    const mail = this.get(mailId);
    if (!mail || (mail.opened && !(claimed && mail.claimable))) return;
    if (!mail.opened) this.unread = Math.max(0, this.unread - 1);
    this.mails = this.mails.map((m) =>
      m === mail ? { ...m, opened: true, claimable: m.claimable && !claimed } : m,
    );
    this.changed.emit();
  }

  private remove(mailId: string): void {
    const mail = this.get(mailId);
    if (!mail) return;
    if (!mail.opened) this.unread = Math.max(0, this.unread - 1);
    this.mails = this.mails.filter((m) => m !== mail);
    this.total = Math.max(0, this.total - 1);
    this.changed.emit();
  }
}
