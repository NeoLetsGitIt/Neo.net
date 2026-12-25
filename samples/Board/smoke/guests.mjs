// 확인용 빈자리 채우기: 정한 방장이 세션을 열면 게스트 여러 명이 들어가 앉기만 한다 (접속하지 않으니 시작 15초 뒤부터 컴퓨터가 대신 둔다).
// node guests.mjs <방장 아이디> <인원> <게임,게임…> [서버=http://localhost:5230] — 끝낼 때까지 돈다
import { sleep } from "./cdp.mjs";

const [host, count, games, server = "http://localhost:5230"] = process.argv.slice(2);

async function api(token, method, path, body) {
  const response = await fetch(`${server}/${path}`, {
    method,
    headers: {
      "Content-Type": "application/json",
      ...(token && { Authorization: `Bearer ${token}` }),
    },
    body: body && JSON.stringify(body),
  });
  if (!response.ok) throw new Error(`${path}: ${response.status} ${await response.text()}`);
  return response.status === 204 ? null : response.json();
}

const guests = [];
for (let i = 0; i < Number(count); i++) {
  const { accessToken } = await api(null, "POST", "api/account/guest", {
    deviceId: crypto.randomUUID().replaceAll("-", ""),
    deviceSecret: Buffer.from(crypto.getRandomValues(new Uint8Array(32))).toString("base64url"),
    deviceName: "smoke",
  });
  await api(accessToken, "PUT", "api/board/me", {
    handle: `손님${Date.now().toString(36).slice(-4)}${i}`,
  });
  guests.push(accessToken);
}
console.log("guests: 준비");

const joined = new Set();
for (; ; await sleep(500)) {
  const rooms = await api(guests[0], "GET", "api/board/rooms").catch(() => []);
  const room = rooms.find(
    (r) =>
      r.host === host &&
      games.split(",").includes(r.game) &&
      r.status === "waiting" &&
      !joined.has(r.id),
  );
  if (!room) continue;
  joined.add(room.id);
  for (const token of guests) {
    await api(token, "POST", `api/board/rooms/${room.id}/join`, { password: null }).catch((e) =>
      console.log(String(e)),
    );
  }
  console.log(`guests: ${room.game} 에 ${guests.length}명`);
}
