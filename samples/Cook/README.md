# 모락모락 부엌 — 합쳐서 요리하는 퍼즐

같은 재료를 끌어다 합쳐 요리를 완성하고 요리책 18칸을 채우는 혼자 하는 웹 게임. 폰과 PC 브라우저에서 된다.
서버와 로그인이 없고, 진행은 그 브라우저에만 저장된다.

## 하는 방법

- **도구를 누르면** 재료가 하나 나온다. 곡식 자루는 밀 · 쌀, 텃밭 바구니는 채소 · 딸기, 냉장고는 달걀 · 우유.
- **같은 것 둘을 합치면** 다음 단계가 된다. 재료마다 6단계이고 4단계부터 요리다 (밀 이삭 → 밀가루 → 반죽 → 식빵 → 샌드위치 → 피자). 끌어다 놓거나, 하나를 고르고 같은 것을 누른다.
- **새 요리를 처음 만들면** 도구를 선물로 받는다 (열한 번). 같은 도구끼리 합치면 별이 늘고 2 · 3단계 재료도 나온다.
- **판이 꽉 차면** 요리를 손님상에 내거나 재료를 버린다. 바로 되돌릴 수 있다.
- 6초 동안 가만히 있으면 합칠 수 있는 짝이 흔들린다.

## 실행

Windows 에서는 [`play/Cook.cmd`](../../play/README.md) 를 더블클릭한다. 명령줄에서는 (Node 22 이상):

```powershell
# 빌드하고 브라우저로 연다 → http://localhost:5240
powershell -ExecutionPolicy Bypass -File samples/Cook/start.ps1

# 같은 공유기의 폰에서도 (http://<이 PC 의 IP>:5240)
powershell -ExecutionPolicy Bypass -File samples/Cook/start.ps1 -Lan
```

화면을 고칠 때는 `clients` 에서 `npm run dev -w @neo/cook-web`. 빌드 결과(`dist`)는 상대 주소라 아무 정적 호스팅에나 올릴 수 있다.

## 코드 둘러보기

```
clients/apps/cook-web/src
├─ game.ts     # 규칙만: 재료 이름 · 단계 · 도구가 주는 확률 · 선물 차례 · 합치기
├─ art.tsx     # 그림 (모두 직접 그린 SVG)
├─ App.tsx     # 판 · 안내 · 요리책
└─ sound.ts    # 효과음
clients/packages/neo-app/src/play   # 끌어 놓기 · 효과음 · 기기 저장 (다른 게임에서도 쓴다)
```

재료 갈래를 더하려면 `game.ts` 의 `chains` 에 이름 여섯, 그것을 주는 도구의 `gives`, `art.tsx` 에 그림 여섯을 넣는다.
