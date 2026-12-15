/**
 * 접속자 목록 · 수 (서버 Neo.Realtime 의 MapNeoPresenceEndpoints — 서버가 여러 대여도 같은 값).
 * C# Neo.Client 의 NeoPresence 와 같은 이름 · 주소. 실시간 접속 · 퇴장은 "@neo/game-client/realtime" 의 onPresenceChanged.
 */
import type { NeoClient } from "./client";
import type { ApiResult } from "./errors";

/** 접속자 목록 한 쪽 (사용자 ID 순서). 다음 쪽은 next 를 after 로 (null 이면 끝). */
export interface OnlineUsersPage {
  userIds: string[];
  next: string | null;
}

/** 접속자 수 (사람 수 — 여러 기기로 접속해도 한 명). */
export interface OnlineCountDto {
  count: number;
}

export const PresenceRoutes = {
  online: "api/presence/online",
  onlineCount: "api/presence/online/count",
  onlinePage: (after?: string | null, take?: number): string => {
    const query: string[] = [];
    if (after != null) query.push(`after=${encodeURIComponent(after)}`);
    if (take != null) query.push(`take=${take}`);
    return query.length === 0
      ? PresenceRoutes.online
      : `${PresenceRoutes.online}?${query.join("&")}`;
  },
} as const;

/** 접속자 목록 · 수 (neo.presence). */
export class NeoPresence {
  constructor(private readonly client: NeoClient) {}

  /** 접속 중인 사용자 ID 한 쪽 (take 기본 100 · 서버 최대 500). */
  getOnlineUsers(after?: string | null, take?: number): Promise<ApiResult<OnlineUsersPage>> {
    return this.client.get<OnlineUsersPage>(PresenceRoutes.onlinePage(after, take));
  }

  /** 접속 중인 사람 수. */
  getOnlineCount(): Promise<ApiResult<OnlineCountDto>> {
    return this.client.get<OnlineCountDto>(PresenceRoutes.onlineCount);
  }
}
