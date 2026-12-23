using Neo.Wander.Server;

// Neo Wander 샘플 서버 — 작은 두 맵(초원 · 숲)을 돌아다니며 골드를 줍는 MMORPG 존 서버.
//   게이트웨이: 게스트 로그인(Neo.Identity) · 캐릭터 API · 입장 티켓(Neo.World)
//   존 서버:   TCP 7777 · WebSocket /world, 20Hz 틱 · AOI · 돌아다니는 NPC · 바닥 골드 · 맵 출구, 캐릭터 지연 저장 · 골드 원장(Neo.Economy) 묶음 반영
Neo.Samples.ProcessSpeed.UseAllCores();   // 백그라운드 · 최소화된 창으로 띄워도 저전력 코어에만 몰리지 않게 (Windows)
var app = await WanderServer.BuildAsync(args);
await app.RunAsync();
