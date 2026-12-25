// 설치한 웹앱의 서비스 워커: 화면 파일만 저장해 빨리 열고, 서버가 안 될 때도 안내 화면을 띄운다.
// 게임 API(/api) · 실시간(/hubs)은 범위(/app/) 밖이라 건드리지 않는다. index.html 은 늘 서버 것을 먼저 써서 새 버전이 바로 보인다.
const CACHE = "neo-board-1";
const shell = new URL("./", self.registration.scope).href;
const assets = new URL("./assets/", self.registration.scope).href;

/** 새 index.html 과 그것이 쓰는 파일을 저장하고, 이제 안 쓰는 옛 파일은 지운다. */
async function store(response) {
  const html = await response.clone().text();
  const cache = await caches.open(CACHE);
  const used = [...html.matchAll(/(?:src|href)="([^"]*\/assets\/[^"]+)"/g)].map(
    (m) => new URL(m[1], shell).href,
  );
  await Promise.all(used.map(async (url) => (await cache.match(url)) ?? cache.add(url)));
  await cache.put(shell, response);
  for (const { url } of await cache.keys()) {
    if (url.startsWith(assets) && !used.includes(url)) await cache.delete(url);
  }
}

self.addEventListener("install", (event) => {
  event.waitUntil(fetch(shell).then(store));
  self.skipWaiting();
});

self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches
      .keys()
      .then((names) => Promise.all(names.filter((n) => n !== CACHE).map((n) => caches.delete(n))))
      .then(() => self.clients.claim()),
  );
});

self.addEventListener("fetch", (event) => {
  const { request } = event;
  if (request.method !== "GET") return;

  if (request.mode === "navigate") {
    event.respondWith(
      fetch(request)
        .then((response) => {
          if (response.ok) event.waitUntil(store(response.clone()).catch(() => {}));
          return response;
        })
        .catch(async () => (await caches.match(shell)) ?? Response.error()),
    );
  } else if (request.url.startsWith(assets)) {
    event.respondWith(caches.match(request).then((hit) => hit ?? fetch(request)));
  }
});
