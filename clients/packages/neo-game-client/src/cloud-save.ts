import type { NeoClient } from "./client";
import type { ApiError } from "./errors";
import type { StorageLike } from "./stores";

export interface CloudSaveOptions<T> {
  /** 서버 MapNeoUserSaves 에 정한 이름. */
  slot: string;
  /** 이 기기에 함께 두는 이름. 계정마다 따로 쓰게 사용자 id 를 넣는다. */
  key: string;
  /** 저장된 것을 검사해 고친다. 읽을 수 없으면 null. */
  read(raw: unknown): T | null;
  storage?: StorageLike;
  /** 바뀐 뒤 이만큼 모았다가 보낸다 (기본 1500ms). */
  delayMs?: number;
  /** 보내지 못했을 때 다시 해 보는 간격 (기본 10000ms). */
  retryMs?: number;
}

export interface CloudSaveState<T> {
  /** saved: 계정에 있다. saving: 곧 보낸다. offline: 보내지 못해 이 기기에만 있다. */
  status: "saved" | "saving" | "offline";
  /** 두 군데서 따로 한 것이 있어 하나를 골라야 한다 (`keep`). 고르기 전에는 저장하지 않는다. */
  conflict: { mine: T; theirs: T; theirsAt: string | null } | null;
}

/** null: 처음 하는 계정이다. */
export type CloudSaveOpened<T> =
  | { ok: true; value: T | null }
  /** unreadable: 이 화면이 모르는 새 형식이다. 덮어쓰지 않게 열지 않는다 — 새로 고치면 된다. */
  | { ok: false; reason: "network" | "unreadable"; error?: ApiError };

interface Local {
  data: unknown;
  version: number;
  dirty: boolean;
}
interface SaveDto {
  data: unknown;
  version: number;
  updatedAtUtc: string | null;
}

/**
 * 하던 것을 계정에 두고 기기를 옮겨 이어 한다 (서버 Neo.Identity 의 MapNeoUserSaves).
 * 이 기기에도 함께 두어 연결이 끊겨도 계속하고, 다시 이어지면 보낸다.
 * 다른 기기가 그사이 저장했으면 덮어쓰지 않고 `state.conflict` 로 묻는다.
 */
export class CloudSave<T> {
  private readonly route: string;
  private readonly storage: StorageLike;
  private value: T | null = null;
  private version = 0;
  private dirty = false;
  private current: CloudSaveState<T> = { status: "saved", conflict: null };
  private readonly listeners = new Set<() => void>();
  private readonly replaced = new Set<(value: T) => void>();
  private timer: ReturnType<typeof setTimeout> | undefined;
  private pushing: Promise<void> | null = null;
  private isClosed = false;

  constructor(
    private readonly client: NeoClient,
    private readonly options: CloudSaveOptions<T>,
  ) {
    this.route = `api/saves/${encodeURIComponent(options.slot)}`;
    this.storage = options.storage ?? globalThis.localStorage;
  }

  get state(): CloudSaveState<T> {
    return this.current;
  }
  /** `state` 가 바뀔 때. 해제 함수를 돌려준다. */
  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };
  /** 다른 기기에서 이어 한 것으로 바뀌었다. 해제 함수를 돌려준다. */
  onReplaced(listener: (value: T) => void): () => void {
    this.replaced.add(listener);
    return () => this.replaced.delete(listener);
  }

  /**
   * 처음 한 번. `mine` 은 계정 없이 이 기기에서 하던 것: 계정이 비어 있으면 그대로 옮기고, 둘 다 있으면 `conflict` 로 묻는다.
   */
  async open(mine?: T | null): Promise<CloudSaveOpened<T>> {
    const local = this.load();
    const read = await this.fetch();
    if (!read.ok) {
      if (read.reason === "unreadable" || !local || mine) return read;
      this.take(local.value, local.version, local.dirty);
      this.set({ status: "offline" });
      this.later(this.options.retryMs ?? 10_000);
      return { ok: true, value: local.value };
    }
    const own = mine ?? (local?.dirty ? local.value : null);
    if (own === null || same(own, read.value)) {
      this.take(read.value, read.version, false);
    } else if (read.value === null || (!mine && read.version === local?.version)) {
      this.take(own, read.version, true);
      this.later(0);
    } else {
      this.take(own, read.version, true);
      this.set({ conflict: { mine: own, theirs: read.value, theirsAt: read.at } });
    }
    return { ok: true, value: this.value };
  }

  save(value: T): void {
    if (this.isClosed || same(value, this.value)) return;
    this.take(value, this.version, true);
    if (this.current.conflict) return;
    if (this.current.status === "saved") this.set({ status: "saving" });
    this.later(this.options.delayMs ?? 1500);
  }

  /** 기다리지 않고 지금 보낸다 (화면을 떠날 때 · 로그아웃 전). 보내지 못해도 이 기기에는 남는다. */
  async flush(): Promise<void> {
    if (this.pushing) await this.pushing;
    if (this.isClosed || !this.dirty || this.current.conflict || this.value === null) return;
    clearTimeout(this.timer);
    this.pushing = this.push(this.value).finally(() => {
      this.pushing = null;
    });
    await this.pushing;
  }

  /** 화면으로 돌아왔을 때: 다른 기기에서 이어 했으면 그것으로 바꾼다. */
  async refresh(): Promise<void> {
    if (this.dirty) return this.flush();
    const read = await this.fetch();
    if (this.isClosed || this.dirty || !read.ok || read.value === null) return;
    if (read.version <= this.version) return;
    this.take(read.value, read.version, false);
    this.tellReplaced(read.value);
  }

  /** 겹친 둘 가운데 남길 것을 고른다. 고르지 않은 것은 사라진다. */
  keep(which: "mine" | "theirs"): void {
    const { conflict } = this.current;
    if (!conflict) return;
    const isMine = which === "mine";
    this.take(conflict[which], this.version, isMine);
    this.set({ conflict: null, status: isMine ? "saving" : "saved" });
    if (isMine) void this.flush();
    this.tellReplaced(conflict[which]);
  }

  /** 그만 쓴다. 다 보냈으면 이 기기의 것을 지운다 (로그아웃). */
  close(): void {
    this.isClosed = true;
    clearTimeout(this.timer);
    if (!this.dirty) this.storage.removeItem(this.options.key);
  }

  private async push(sent: T): Promise<void> {
    const result = await this.client.put<void>(this.route, sent, { ifMatch: this.version });
    if (this.isClosed) return;
    if (result.isSuccess) return this.sent(sent, this.version + 1);
    if (result.error.status === 412) {
      const read = await this.fetch();
      if (this.isClosed) return;
      if (read.ok && read.value !== null) {
        // 지난번에 보낸 것이 들어갔는데 답만 못 받았다
        if (same(sent, read.value)) return this.sent(sent, read.version);
        this.version = read.version;
        const mine = this.value as T;
        return this.set({ conflict: { mine, theirs: read.value, theirsAt: read.at } });
      }
    }
    this.set({ status: "offline" });
    this.later(this.options.retryMs ?? 10_000);
  }

  private sent(sent: T, version: number) {
    const isLast = same(sent, this.value);
    this.take(this.value, version, !isLast);
    this.set({ status: isLast ? "saved" : "saving" });
    if (!isLast) this.later(this.options.delayMs ?? 1500);
  }

  private async fetch() {
    const result = await this.client.get<SaveDto>(this.route);
    if (!result.isSuccess) return { ok: false, reason: "network", error: result.error } as const;
    const { data, version, updatedAtUtc: at } = result.value;
    if (data === null) return { ok: true, value: null, version, at } as const;
    const value = this.options.read(data);
    if (value === null) return { ok: false, reason: "unreadable" } as const;
    return { ok: true, value, version, at } as const;
  }

  private later(ms: number) {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => void this.flush(), ms);
  }
  private set(change: Partial<CloudSaveState<T>>) {
    this.current = { ...this.current, ...change };
    for (const listener of Array.from(this.listeners)) listener();
  }
  private tellReplaced(value: T) {
    for (const listener of Array.from(this.replaced)) listener(value);
  }

  private take(value: T | null, version: number, dirty: boolean) {
    this.value = value;
    this.version = version;
    this.dirty = dirty;
    if (value === null) return;
    try {
      const local: Local = { data: value, version, dirty };
      this.storage.setItem(this.options.key, JSON.stringify(local));
    } catch {
      // 저장소가 막혔거나 가득 찼다. 계정에는 계속 보낸다
    }
  }
  private load(): { value: T; version: number; dirty: boolean } | null {
    try {
      const local = JSON.parse(this.storage.getItem(this.options.key) ?? "null") as Local | null;
      const value = local && this.options.read(local.data);
      return value ? { value, version: local.version, dirty: local.dirty } : null;
    } catch {
      return null;
    }
  }
}

const same = (a: unknown, b: unknown) => a === b || JSON.stringify(a) === JSON.stringify(b);
