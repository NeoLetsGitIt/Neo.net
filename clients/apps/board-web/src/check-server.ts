import { t } from "./text";

/** 보드게임 서버가 맞는지 물어본다: 로그인 전이라 401 이 정답. */
export async function checkServer(origin: string): Promise<boolean> {
  try {
    const response = await fetch(`${origin}/api/board/games`, {
      signal: AbortSignal.timeout(10_000),
    });
    return response.status === 401;
  } catch (e) {
    console.warn(t("room_server.health_failed"), origin, String(e));
    return false;
  }
}
