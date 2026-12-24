/**
 * 우편 (C# Neo.Client.World WorldMailbox 와 같다): 우편함 자리 · 우편값, 읽지 않은 수, 받아 온 목록.
 * 목록은 requestMail() 로 받는다 — 새 우편이 오면 arrived 만 온다 (다시 받을지는 화면이 정한다).
 */
import {
  type ItemStack,
  MailArrived,
  MailCatalog,
  MailClaim,
  MailContent,
  MailDelete,
  type MailInfo,
  MailList,
  MailListRequest,
  MailOpen,
  MailResult,
  MailSend,
  type QuestNpcInfo,
} from "@neo/world-protocol";
import { Signal } from "./combat";
import { WorldMailActions, WorldMailResultCodes } from "./generated/constants.g";
import type { WorldRoute, WorldSender } from "./sender";

export { WorldMailActions, WorldMailKinds, WorldMailResultCodes } from "./generated/constants.g";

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

  /** 받을 메시지를 연결한다 (WorldConnection 이 만들 때). */
  attach(route: WorldRoute): void {
    route(MailCatalog, (m) => this.catalog(m));
    route(MailList, (m) => this.list(m));
    route(MailContent, (m) => this.content(m));
    route(MailArrived, (m) => this.handleArrived(m));
    route(MailResult, (m) => this.handleResult(m));
  }
}

type Self = WorldSender & { readonly mail: WorldMailbox };

/** 우편 요청 — WorldConnection 의 메서드가 된다 (connection.openMail(…)). 답은 mail 의 신호로 온다. */
export const mailRequests = {
  /** 받은 우편 목록을 달라 → mail.changed. */
  requestMail(this: Self): boolean {
    return this.send(MailListRequest, {});
  },

  /** 우편을 읽는다 (읽음 표시) → mail.opened. */
  openMail(this: Self, mailId: string): boolean {
    return this.send(MailOpen, { mailId });
  },

  /**
   * 캐릭터 이름으로 우편을 보낸다 (접속하지 않은 캐릭터도). 첨부 · 우편값은 바로 빠진다 — 모두 되거나 하나도 안 된다.
   * 거래할 수 없는 아이템은 안 되고, 계정 귀속은 같은 계정의 캐릭터에게만. 결과는 mail.result (send).
   */
  sendMail(
    this: Self,
    to: string,
    subject: string,
    body = "",
    gold = 0,
    items: { itemId: number; count: number }[] = [],
  ): boolean {
    return this.send(MailSend, { to, subject, body, gold, items });
  },

  /** 첨부를 모두 받는다 (가방 칸이 있어야). 결과는 mail.result (claim). */
  claimMail(this: Self, mailId: string): boolean {
    return this.send(MailClaim, { mailId });
  },

  /** 우편을 지운다 (받지 않은 첨부가 있으면 거절된다). */
  deleteMail(this: Self, mailId: string): boolean {
    return this.send(MailDelete, { mailId });
  },
};
