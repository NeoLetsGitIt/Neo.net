// 예시 컴포넌트: 로그인(또는 게스트) → 실시간 허브 연결 → 서버 푸시를 Label 에 표시.
// 씬에 빈 노드를 만들고 이 컴포넌트를 붙인 뒤 EditBox 두 개 · Label · 버튼(onLogin, onGuest, onLogout)을 연결한다.
// 서버 예: samples/Heroes (허브 /hubs/heroes, 메시지 "heroes.registered").
import type { NeoClient } from "@neo/game-client";
import { NeoRealtimeConnection } from "@neo/game-client/realtime";
import { _decorator, Component, EditBox, Label, sys } from "cc";
import { createCocosNeoClient } from "./NeoCocos";

const { ccclass, property } = _decorator;

interface HeroRegistered {
  id: number;
  name: string;
}

@ccclass("NeoLoginSample")
export class NeoLoginSample extends Component {
  @property
  baseUrl = "http://localhost:5000";

  @property
  hubPath = "/hubs/heroes";

  @property(EditBox)
  email: EditBox | null = null;

  @property(EditBox)
  password: EditBox | null = null;

  @property(Label)
  status: Label | null = null;

  private neo: NeoClient | null = null;
  private hub: NeoRealtimeConnection | null = null;
  private readonly unsubscribe: Array<() => void> = [];

  async start() {
    const neo = createCocosNeoClient({ baseUrl: this.baseUrl });
    this.neo = neo;
    this.unsubscribe.push(
      neo.auth.onSessionEnded((reason) => {
        this.show(`세션 종료: ${reason}`);
        void this.hub?.stop();
      }),
    );
    // 지난번 세션이 있으면 이어간다 (만료 60초 전 · 401 때 자동 갱신)
    if (await neo.auth.restore()) await this.connect();
    else this.show("로그인하세요");
  }

  async onLogin() {
    if (!this.neo) return;
    const result = await this.neo.auth.login(this.email?.string ?? "", this.password?.string ?? "");
    if (!result.isSuccess) {
      // 2단계 인증이 켜진 계정은 result.error.code === "two_factor_required" — 코드 입력 화면을 띄운다
      this.show(result.error.message);
      return;
    }
    await this.connect();
  }

  async onGuest() {
    if (!this.neo) return;
    const result = await this.neo.auth.loginAsGuest();
    if (!result.isSuccess) {
      this.show(result.error.message);
      return;
    }
    await this.connect();
  }

  async onLogout() {
    await this.hub?.stop();
    await this.neo?.auth.logout();
    this.show("로그아웃");
  }

  onDestroy() {
    for (const off of this.unsubscribe) off();
    void this.hub?.stop();
  }

  private async connect() {
    if (!this.neo) return;
    // 네이티브에는 브라우저 협상(negotiate)용 fetch 가 없을 수 있으므로 WebSocket 으로 바로 붙는다
    let hub = this.hub;
    if (!hub) {
      hub = new NeoRealtimeConnection(this.neo, this.hubPath, { webSocketsOnly: sys.isNative });
      this.hub = hub;
      this.unsubscribe.push(
        hub.on<HeroRegistered>("heroes.registered", (hero) => this.show(`새 영웅: ${hero.name}`)),
        hub.onStateChanged((state) => this.show(`실시간: ${state}`)),
        hub.onKicked(() => this.show("다른 기기에서 접속해 연결이 끊겼습니다")),
      );
    }
    const started = await hub.start();
    this.show(
      started.isSuccess ? `${this.neo.auth.user?.displayName ?? ""} 접속` : started.error.message,
    );
  }

  private show(text: string) {
    if (this.status) this.status.string = text;
  }
}
