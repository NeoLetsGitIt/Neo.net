/**
 * SDK(@neo/game-client)를 감싼 게임 동작 — 화면(DropMain.ts)과 헤드리스 시나리오(test/scenario.test.ts)가 함께 쓴다. 엔진(cc)에 의존하지 않는다.
 *   로그인(지난 세션 → 없으면 게스트) · 실시간 허브(순위 변경 · 접속 / 퇴장 알림) · 새 판 · 결과 제출(멱등 키, 네트워크 오류면 같은 키로 한 번 더) ·
 *   순위표 · 지갑(coin) · 접속자 수
 */
import { type ApiResult, NeoClient } from "@neo/game-client";
import { NeoRealtimeConnection, type NeoRealtimeOptions } from "@neo/game-client/realtime";
import {
  type DropGameDto,
  type DropResultDto,
  DropRoutes,
  type LeaderboardChangedDto,
  type LeaderboardDto,
  type LeaderboardPeriod,
} from "./DropApi";

export class DropSession {
  hub: NeoRealtimeConnection | null = null;
  readonly leaderboardChanged = new Set<(change: LeaderboardChangedDto) => void>();
  readonly onlineChanged = new Set<() => void>();
  readonly kicked = new Set<(reason: string) => void>();

  constructor(readonly neo: NeoClient) {}

  /** 지난번 세션을 이어가고, 없으면 게스트로 (같은 기기면 같은 계정). */
  async signIn(): Promise<ApiResult<unknown>> {
    if (await this.neo.auth.restore()) return this.neo.auth.me();
    return this.neo.auth.loginAsGuest();
  }

  /** 실시간 허브 — 순위 변경 알림, 접속 · 퇴장 알림(→ 접속자 수 다시 읽기), 다른 기기 접속으로 끊김. */
  async connect(options: NeoRealtimeOptions = {}): Promise<ApiResult<void>> {
    const hub = new NeoRealtimeConnection(this.neo, DropRoutes.hub, options);
    hub.on<LeaderboardChangedDto>(DropRoutes.leaderboardChangedEvent, (change) => {
      for (const handler of this.leaderboardChanged) handler(change);
    });
    hub.onPresenceChanged(() => {
      for (const handler of this.onlineChanged) handler();
    });
    hub.onKicked((reason) => {
      for (const handler of this.kicked) handler(reason);
    });
    this.hub = hub;
    return hub.start();
  }

  startGame(): Promise<ApiResult<DropGameDto>> {
    return this.neo.post<DropGameDto>(DropRoutes.games);
  }

  /** 결과 제출. 응답을 못 받으면(네트워크 오류) 같은 멱등 키로 한 번 더 — 서버는 한 번만 반영하고 같은 응답을 준다. */
  async submit(
    gameId: string,
    actions: string,
    score: number,
    lines: number,
  ): Promise<ApiResult<DropResultDto>> {
    const idempotencyKey = NeoClient.newIdempotencyKey();
    const body = { actions, score, lines };
    const first = await this.neo.post<DropResultDto>(DropRoutes.result(gameId), body, {
      idempotencyKey,
    });
    if (first.isSuccess || !first.error.isNetworkError) return first;
    return this.neo.post<DropResultDto>(DropRoutes.result(gameId), body, { idempotencyKey });
  }

  leaderboard(period: LeaderboardPeriod, take = 10): Promise<ApiResult<LeaderboardDto>> {
    return this.neo.get<LeaderboardDto>(`${DropRoutes.leaderboard}?period=${period}&take=${take}`);
  }

  async coins(): Promise<number | null> {
    const wallet = await this.neo.economy.getWallet();
    if (!wallet.isSuccess) return null;
    return wallet.value.currencies.find((c) => c.code === DropRoutes.coin)?.amount ?? 0;
  }

  async onlineCount(): Promise<number | null> {
    const count = await this.neo.presence.getOnlineCount();
    return count.isSuccess ? count.value.count : null;
  }

  async close(): Promise<void> {
    await this.hub?.stop();
  }
}
