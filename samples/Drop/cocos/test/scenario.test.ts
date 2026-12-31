// 헤드리스 시나리오 — 실제 서버에 붙여 Cocos 화면과 같은 흐름(DropSession · DropRules · DropBot)을 돈다. 엔진(cc) 없이 Node 에서.
//   서버:  dotnet run --project samples/Drop/Neo.Drop.Server --urls http://localhost:5090
//   실행:  cd clients; $env:NEO_DROP_URL="http://localhost:5090"; npx vitest run --config ../samples/Drop/cocos/vitest.config.mjs
// NEO_DROP_URL 이 없으면 건너뛴다 (CI 는 같은 흐름을 C# 테스트 tests/Samples/Neo.Drop.Tests 로 돈다).
import { MemoryDeviceCredentialStore, NeoClient } from "@neo/game-client";
import { DropErrors, type DropResultDto, DropRoutes } from "../assets/scripts/DropApi";
import { DropSession } from "../assets/scripts/DropSession";
import { playPieces } from "../assets/scripts/game/DropBot";
import { DropEngine, Height, Width } from "../assets/scripts/game/DropRules";

const url = process.env.NEO_DROP_URL;

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
async function waitFor(condition: () => boolean, ms = 5000) {
  const until = Date.now() + ms;
  while (!condition() && Date.now() < until) await sleep(50);
  return condition();
}

function newSession(devices = new MemoryDeviceCredentialStore()) {
  return new DropSession(
    new NeoClient({
      baseUrl: url!,
      deviceCredentialStore: devices,
      clientVersion: "drop-scenario/1.0",
    }),
  );
}

/** 서버가 준 시드로 봇이 조각 n 개를 두고, 서버가 요구하는 최소 시간(조각당 100ms)을 기다린다. */
async function play(session: DropSession, pieces: number) {
  const game = await session.startGame();
  expect(game.isSuccess).toBe(true);
  const { engine, actions } = playPieces(game.value!.seed, pieces, game.value!.points);
  await sleep(engine.pieces * 100 + 300);
  return { game: game.value!, engine, actions };
}

describe.skipIf(!url)("Neo Drop scenario (live server)", () => {
  it("guest plays, submits a verified score, gets coins and shows up on the leaderboard", async () => {
    const devices = new MemoryDeviceCredentialStore();
    const a = newSession(devices);
    expect((await a.signIn()).isSuccess).toBe(true);
    const me = a.neo.auth.user!;
    const changes: string[] = [];
    let presenceEvents = 0;
    let kicked: string | null = null;
    a.leaderboardChanged.add((c) => changes.push(c.userId));
    a.onlineChanged.add(() => presenceEvents++);
    a.kicked.add((reason) => (kicked = reason));
    expect((await a.connect()).isSuccess).toBe(true);
    expect(await a.onlineCount()).toBeGreaterThanOrEqual(1);
    const coinsBefore = (await a.coins())!;

    const { game, engine, actions } = await play(a, 30);
    expect([game.width, game.height]).toEqual([Width, Height]);
    expect(engine.pieces).toBe(30);

    // 점수를 부풀리면 서버가 다시 둔 점수와 달라 거절
    const cheat = await a.neo.post(
      DropRoutes.result(game.gameId),
      { actions, score: engine.score + 999, lines: engine.lines },
      { idempotencyKey: NeoClient.newIdempotencyKey() },
    );
    expect(cheat.error?.code).toBe(DropErrors.scoreMismatch);
    expect(cheat.error?.details.extensions).toEqual({ score: engine.score, lines: engine.lines }); // 서버가 계산한 값

    // 맞는 기록 → 서버 계산 점수 = 로컬 점수, 보상 coin
    const key = NeoClient.newIdempotencyKey();
    const body = { actions, score: engine.score, lines: engine.lines };
    const result = await a.neo.post<DropResultDto>(DropRoutes.result(game.gameId), body, {
      idempotencyKey: key,
    });
    expect(result.isSuccess).toBe(true);
    const r = result.value!;
    expect([r.score, r.lines, r.pieces]).toEqual([engine.score, engine.lines, 30]);
    expect(r.reward).toBe(Math.min(500, engine.lines * 5 + Math.floor(engine.score / 100)));
    expect(r.coins).toBe(coinsBefore + r.reward);

    // 같은 키 → 같은 응답 (보상 한 번), 다른 키 → 이미 제출
    expect(
      (
        await a.neo.post<DropResultDto>(DropRoutes.result(game.gameId), body, {
          idempotencyKey: key,
        })
      ).value,
    ).toEqual(r);
    expect((await a.submit(game.gameId, actions, engine.score, engine.lines)).error?.code).toBe(
      DropErrors.alreadySubmitted,
    );
    expect(await a.coins()).toBe(coinsBefore + r.reward);

    // 순위표 반영 (전체 · 일간)
    const all = (await a.leaderboard("all", 100)).value!;
    expect(all.me?.rank).toBe(r.rank);
    expect(all.me?.score).toBe(r.best);
    const daily = (await a.leaderboard("daily", 100)).value!;
    expect(daily.me?.rank).toBe(r.dailyRank);
    if (r.rank <= 10 && r.newBest) expect(await waitFor(() => changes.includes(me.id))).toBe(true);

    // 다른 플레이어가 들어오면 접속 알림 · 접속자 수, 점수를 내면 순위표에
    const b = newSession();
    expect((await b.signIn()).isSuccess).toBe(true);
    expect((await b.connect()).isSuccess).toBe(true);
    expect(await waitFor(() => presenceEvents > 0)).toBe(true);
    expect(await a.onlineCount()).toBeGreaterThanOrEqual(2);
    const other = await play(b, 60);
    const bResult = (
      await b.submit(other.game.gameId, other.actions, other.engine.score, other.engine.lines)
    ).value!;
    expect(bResult.score).toBe(other.engine.score);
    const after = (await a.leaderboard("all", 100)).value!;
    expect(
      after.entries.some((e) => e.userId === b.neo.auth.user!.id && e.score === bResult.best),
    ).toBe(true);
    if (bResult.rank <= 10 && bResult.newBest)
      expect(await waitFor(() => changes.includes(b.neo.auth.user!.id))).toBe(true);
    await b.close();

    // 같은 기기 자격으로 다시 접속 → 앞 연결 kick
    const again = newSession(devices);
    expect((await again.signIn()).isSuccess).toBe(true);
    expect(again.neo.auth.user!.id).toBe(me.id);
    expect((await again.connect()).isSuccess).toBe(true);
    expect(await waitFor(() => kicked !== null)).toBe(true);
    expect(kicked).toBe("duplicate");
    await again.close();
    await a.close();

    // 로컬 규칙과 서버 규칙이 같은 줄 수를 지웠다
    expect(DropEngine.replay(game.seed, actions, game.points).lines).toBe(r.lines);
  });
});
