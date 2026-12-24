import type { WorldMessageCodec } from "@neo/world-protocol";

/** 기능의 요청(partyRequests · tradeRequests …)이 쓰는 연결의 모습. */
export interface WorldSender {
  send<T>(codec: WorldMessageCodec<T>, message: T): boolean;
  chat(channel: number, text: string, target?: string): boolean;
}

/** 기능의 상태가 받을 메시지를 연결한다 (on() 처리기보다 먼저 불린다). */
export type WorldRoute = <T>(codec: WorldMessageCodec<T>, handler: (message: T) => void) => void;
