/**
 * Neo Drop 화면 (Cocos Creator 3.8). 씬에는 아무것도 두지 않고, 씬이 뜨면 이 스크립트가 카메라 · 캔버스 · 판 · 글자를 만든다
 * (에디터 없이 파일만으로 프로젝트를 유지하려는 것 — 실제 게임은 에디터에서 노드를 배치해도 된다).
 *
 * 조작: ← → 이동 · ↑ 회전 · ↓ 한 칸 내림 · Space 바로 떨어뜨리기 · Q 이 판 끝내고 제출 · Enter 새 판 · Tab 전체 / 오늘 순위 전환
 * 주소 인자: ?api=http://서버:5090 (없으면 이 페이지를 준 서버, 미리보기면 http://localhost:5090) · ?bot=1&pieces=40 자동 플레이 후 제출 (검증용)
 */
import {
  Camera,
  Canvas,
  Color,
  Director,
  director,
  type EventKeyboard,
  Graphics,
  game,
  HorizontalTextAlignment,
  Input,
  input,
  KeyCode,
  Label,
  Layers,
  Node,
  ResolutionPolicy,
  sys,
  UITransform,
  Vec3,
  VerticalTextAlignment,
  view,
} from "cc";
import type { DropGameDto, DropResultDto, LeaderboardPeriod } from "./DropApi";
import { DropSession } from "./DropSession";
import { t } from "./DropText";
import { planMove } from "./game/DropBot";
import { DropEngine, Height, shapeCells, Width } from "./game/DropRules";
import { createCocosNeoClient } from "./NeoCocos";

const DesignWidth = 1280;
const DesignHeight = 720;
const CellSize = 36;
const BoardLeft = -DesignWidth / 2 + 120;
const BoardTop = (Height * CellSize) / 2;

/** 조각 색 (단순한 단색 — 이 샘플만의 배색). */
const PieceColors = [
  new Color(64, 200, 190), // Bar
  new Color(240, 170, 60), // Bend
  new Color(235, 95, 120), // Block
  new Color(150, 210, 80), // Fork
  new Color(150, 120, 230), // Step
  new Color(90, 160, 240), // Hook
];
const Background = new Color(18, 22, 34);
const Grid = new Color(36, 42, 60);
const Ghost = new Color(255, 255, 255, 40);

type Phase = "loading" | "ready" | "playing" | "submitting" | "result" | "error";

interface DropCheck {
  done: boolean;
  ok: boolean;
  lines: string[];
  result?: DropResultDto;
}

class DropView {
  private readonly session: DropSession;
  private readonly params = new URLSearchParams(sys.isBrowser ? location.search : "");
  private readonly bot = this.params.get("bot") === "1";
  private readonly botPieces = Number(this.params.get("pieces") ?? "40");
  private readonly check: DropCheck = { done: false, ok: false, lines: [] };

  private phase: Phase = "loading";
  private engine: DropEngine | null = null;
  private game: DropGameDto | null = null;
  private actions = "";
  private gravityMs = 0;
  private botQueue = "";
  private botMs = 0;
  private period: LeaderboardPeriod = "all";
  private status = t("drop.logging_in");
  private coins: number | null = null;
  private online: number | null = null;
  private best: number | null = null;
  private board = "";

  private readonly graphics: Graphics;
  private readonly hud: Label;
  private readonly ranking: Label;
  private readonly message: Label;

  constructor(root: Node) {
    this.session = new DropSession(
      createCocosNeoClient({ baseUrl: this.baseUrl(), clientVersion: "neo-drop/1.0" }),
    );
    (globalThis as Record<string, unknown>).__neoDrop = this.check;

    this.graphics = child(root, "Board", 0, 0, DesignWidth, DesignHeight).addComponent(Graphics);
    this.hud = label(root, "Hud", BoardLeft + Width * CellSize + 60, 110, 300, 300, 26);
    this.ranking = label(root, "Ranking", 260, 250, 360, 520, 22);
    this.message = label(root, "Message", BoardLeft + Width * CellSize + 60, -200, 400, 160, 24);

    input.on(Input.EventType.KEY_DOWN, (e: EventKeyboard) => this.onKey(e.keyCode));
    void this.start();
  }

  private baseUrl(): string {
    const api = this.params.get("api");
    if (api) return api;
    if (sys.isBrowser && /^https?:$/.test(location.protocol) && location.port !== "7456")
      return new URL(".", location.href).href; // 하위 경로(/drop/)에 올려도 그 아래의 api · hubs 를 부른다
    return "http://localhost:5090";
  }

  private log(ok: boolean, what: string) {
    this.check.lines.push(`${ok ? "ok  " : "FAIL"} ${what}`);
    console.log(`[neo-drop] ${ok ? "ok  " : "FAIL"} ${what}`);
  }

  private async start() {
    const signedIn = await this.session.signIn();
    this.log(signedIn.isSuccess, "로그인 (지난 세션 또는 게스트)");
    if (!signedIn.isSuccess) {
      this.fail(t("drop.login_failed", signedIn.error.message));
      return;
    }

    this.session.leaderboardChanged.add(() => void this.refreshBoard());
    this.session.onlineChanged.add(() => void this.refreshOnline());
    this.session.kicked.add(() => {
      this.status = t("drop.kicked");
    });
    const hub = await this.session.connect({ webSocketsOnly: sys.isNative });
    this.log(hub.isSuccess, "실시간 허브 연결");

    await Promise.all([this.refreshCoins(), this.refreshOnline(), this.refreshBoard()]);
    this.log(this.online !== null && this.online >= 1, `접속자 수 ${this.online}`);
    this.phase = "ready";
    this.status = t("drop.ready");
    if (this.bot) void this.newGame();
  }

  private fail(message: string) {
    this.phase = "error";
    this.status = message;
    this.finishCheck();
  }

  private finishCheck() {
    this.check.ok = this.check.lines.every((l) => l.startsWith("ok"));
    this.check.done = true;
    console.log(this.check.ok ? "DROP_CHECK_OK" : "DROP_CHECK_FAILED");
  }

  private async newGame() {
    if (this.phase === "loading" || this.phase === "playing" || this.phase === "submitting") return;
    this.status = t("drop.starting");
    const game = await this.session.startGame();
    if (!game.isSuccess) {
      this.status = game.error.isRateLimited
        ? t("drop.start_too_often")
        : t("drop.start_failed", game.error.message);
      return;
    }
    this.game = game.value;
    this.engine = new DropEngine(game.value.seed, game.value.points);
    this.actions = "";
    this.gravityMs = 0;
    this.botQueue = "";
    this.phase = "playing";
    this.status = this.bot ? t("drop.bot_playing", this.botPieces) : "";
  }

  /** 동작을 판에 두고 기록한다 — 서버가 같은 기록을 다시 둔다. */
  private act(action: string) {
    if (this.phase !== "playing" || !this.engine) return;
    this.engine.apply(action);
    this.actions += action;
    if (action === "D" || action === "H") this.gravityMs = 0;
    if (this.engine.over) void this.submit();
  }

  private async submit() {
    if (!this.engine || !this.game || this.phase !== "playing") return;
    const engine = this.engine;
    if (engine.pieces === 0) {
      this.phase = "ready";
      this.status = t("drop.nothing_placed");
      return;
    }
    this.phase = "submitting";
    this.status = t("drop.submitting");
    const result = await this.session.submit(
      this.game.gameId,
      this.actions,
      engine.score,
      engine.lines,
    );
    if (!result.isSuccess) {
      this.log(false, `제출 ${result.error.code}`);
      this.phase = "result";
      this.status = result.error.isRateLimited
        ? t("drop.submit_too_often")
        : t("drop.submit_failed", result.error.message, result.error.code);
      if (this.bot) this.finishCheck();
      return;
    }

    const r = result.value;
    this.check.result = r;
    this.log(
      r.score === engine.score && r.lines === engine.lines,
      `서버가 다시 둔 점수 ${r.score} · 줄 ${r.lines}`,
    );
    this.coins = r.coins;
    this.best = r.best;
    this.phase = "result";
    this.status = t(
      "drop.result",
      r.newBest ? t("drop.new_best") : "",
      r.score,
      r.reward,
      r.rank,
      r.dailyRank,
    );
    await this.refreshBoard();
    if (this.bot) {
      const board = await this.session.leaderboard("all", 100);
      this.log(
        board.isSuccess && board.value.me?.rank === r.rank && board.value.me.score === r.best,
        "순위표에 반영",
      );
      const coins = await this.session.coins();
      this.log(coins === r.coins, `지갑 coin ${coins}`);
      this.finishCheck();
    }
  }

  private async refreshCoins() {
    this.coins = await this.session.coins();
  }

  private async refreshOnline() {
    this.online = await this.session.onlineCount();
  }

  private async refreshBoard() {
    const result = await this.session.leaderboard(this.period, 10);
    if (!result.isSuccess) {
      this.board = t("board.failed", result.error.code);
      return;
    }
    const lines = result.value.entries.map(
      (e) => `${String(e.rank).padStart(2)}. ${shortName(e.name)}  ${e.score}`,
    );
    const me = result.value.me;
    if (me) this.best = this.period === "all" ? me.score : this.best;
    this.board = t(
      "board.text",
      t(this.period === "all" ? "board.all" : "board.daily"),
      lines.join("\n") || t("board.empty"),
      me ? t("board.my_rank", me.rank, me.score) : "-",
    );
  }

  private onKey(key: KeyCode) {
    if (this.bot) return;
    switch (key) {
      case KeyCode.ARROW_LEFT:
        this.act("L");
        break;
      case KeyCode.ARROW_RIGHT:
        this.act("R");
        break;
      case KeyCode.ARROW_UP:
        this.act("C");
        break;
      case KeyCode.ARROW_DOWN:
        this.act("D");
        break;
      case KeyCode.SPACE:
        this.act("H");
        break;
      case KeyCode.KEY_Q:
        void this.submit();
        break;
      case KeyCode.ENTER:
        void this.newGame();
        break;
      case KeyCode.TAB:
        this.period = this.period === "all" ? "daily" : "all";
        void this.refreshBoard();
        break;
    }
  }

  update(dt: number) {
    const engine = this.engine;
    if (this.phase === "playing" && engine) {
      if (this.bot) {
        this.botMs += dt * 1000;
        while (this.botMs >= 40 && this.phase === "playing") {
          this.botMs -= 40;
          if (engine.pieces >= this.botPieces) {
            void this.submit();
            break;
          }
          if (!this.botQueue) this.botQueue = planMove(engine);
          this.act(this.botQueue[0]!);
          this.botQueue = this.botQueue.slice(1);
        }
      } else {
        this.gravityMs += dt * 1000;
        const { fall } = this.game!;
        const interval = Math.max(
          fall.fastestMs,
          fall.slowestMs - (engine.level - 1) * fall.fasterPerLevelMs,
        );
        if (this.gravityMs >= interval) this.act("D");
      }
    }
    this.draw();
  }

  private draw() {
    const g = this.graphics;
    g.clear();
    g.fillColor = Background;
    g.rect(BoardLeft - 6, -BoardTop - 6, Width * CellSize + 12, Height * CellSize + 12);
    g.fill();
    g.strokeColor = Grid;
    g.lineWidth = 1;
    for (let x = 0; x <= Width; x++) {
      g.moveTo(BoardLeft + x * CellSize, -BoardTop);
      g.lineTo(BoardLeft + x * CellSize, BoardTop);
    }
    for (let y = 0; y <= Height; y++) {
      g.moveTo(BoardLeft, BoardTop - y * CellSize);
      g.lineTo(BoardLeft + Width * CellSize, BoardTop - y * CellSize);
    }
    g.stroke();

    const engine = this.engine;
    if (engine) {
      for (let y = 0; y < Height; y++)
        for (let x = 0; x < Width; x++) {
          const v = engine.cell(x, y);
          if (v) this.cell(x, y, PieceColors[v - 1]!);
        }
      if (!engine.over) {
        const ghost = engine.dropDistance();
        for (const [cx, cy] of shapeCells(engine.kind, engine.rotation)) {
          this.cell(engine.x + cx, engine.y + cy + ghost, Ghost);
          this.cell(engine.x + cx, engine.y + cy, PieceColors[engine.kind]!);
        }
      }
      // 다음 조각
      for (const [cx, cy] of shapeCells(engine.next, 0))
        this.cell(Width + 2 + cx, 1 + cy, PieceColors[engine.next]!);
    }

    this.hud.string = [
      t("app.name"),
      "",
      t("hud.score", engine?.score ?? 0),
      t("hud.lines", engine?.lines ?? 0),
      t("hud.level", engine?.level ?? 1),
      t("hud.best", this.best ?? "-"),
      t("hud.coin", this.coins ?? "-"),
      t("hud.online", this.online ?? "-"),
    ].join("\n");
    this.ranking.string = this.board;
    this.message.string = this.status;
  }

  private cell(x: number, y: number, color: Color) {
    const g = this.graphics;
    g.fillColor = color;
    g.roundRect(
      BoardLeft + x * CellSize + 2,
      BoardTop - (y + 1) * CellSize + 2,
      CellSize - 4,
      CellSize - 4,
      5,
    );
    g.fill();
  }
}

function shortName(name: string): string {
  return name.length > 14 ? `${name.slice(0, 12)}…` : name;
}

function child(
  parent: Node,
  name: string,
  x: number,
  y: number,
  width: number,
  height: number,
): Node {
  const node = new Node(name);
  node.layer = Layers.Enum.UI_2D;
  node.addComponent(UITransform).setContentSize(width, height);
  node.setPosition(new Vec3(x, y, 0));
  parent.addChild(node);
  return node;
}

function label(
  parent: Node,
  name: string,
  x: number,
  y: number,
  width: number,
  height: number,
  size: number,
): Label {
  const node = child(parent, name, x + width / 2, y - height / 2, width, height);
  const text = node.addComponent(Label);
  text.fontSize = size;
  text.lineHeight = size + 8;
  text.overflow = Label.Overflow.CLAMP;
  text.horizontalAlign = HorizontalTextAlignment.LEFT;
  text.verticalAlign = VerticalTextAlignment.TOP;
  text.color = new Color(230, 234, 245);
  return text;
}

/** 씬이 뜨면 카메라 · 캔버스를 만들고 화면을 붙인다. */
director.once(Director.EVENT_AFTER_SCENE_LAUNCH, () => {
  view.setDesignResolutionSize(DesignWidth, DesignHeight, ResolutionPolicy.SHOW_ALL);
  const scene = director.getScene()!;
  const root = new Node("Canvas");
  root.layer = Layers.Enum.UI_2D;
  root.addComponent(UITransform).setContentSize(DesignWidth, DesignHeight);
  scene.addChild(root);
  root.setPosition(new Vec3(DesignWidth / 2, DesignHeight / 2, 0));

  const cameraNode = new Node("Camera");
  cameraNode.layer = Layers.Enum.UI_2D;
  root.addChild(cameraNode);
  cameraNode.setPosition(new Vec3(0, 0, 1000));
  const camera = cameraNode.addComponent(Camera);
  camera.projection = Camera.ProjectionType.ORTHO;
  camera.orthoHeight = DesignHeight / 2;
  camera.visibility = Layers.Enum.UI_2D;
  camera.clearFlags = Camera.ClearFlag.SOLID_COLOR;
  camera.clearColor = new Color(10, 12, 20, 255);
  root.addComponent(Canvas).cameraComponent = camera;

  const dropView = new DropView(root);
  director.on(Director.EVENT_AFTER_UPDATE, () => dropView.update(game.deltaTime));
});
