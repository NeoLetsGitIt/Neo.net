// 번들 진입점 — 페이지 전역에 하나만 둔다 (NeoRealtime.jslib 가 globalThis.NeoRealtimeBridge 를 쓴다).
import { NeoRealtimeBridge } from "./bridge";

const host = globalThis as { NeoRealtimeBridge?: NeoRealtimeBridge };
host.NeoRealtimeBridge ??= new NeoRealtimeBridge();
