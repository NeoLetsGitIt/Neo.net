import { NeoClient, type TransportRequest } from "@neo/game-client";
import { describe, expect, it } from "vitest";
import { createConfigApi, toSaveConfigServerRequest } from "./index";

/** 생성 TS 클라이언트(tsClient)가 서버 계약대로 부르는지 — 경로 · 쿼리 · If-Match · 결과. */
describe("generated ConfigServerApi", () => {
  const server = {
    configServerId: 7,
    serverType: 1,
    hostName: "web 01",
    serverNo: null,
    registeredTime: "2026-12-01T00:00:00",
    rowVersion: 3,
  };

  function api(reply: (r: TransportRequest) => { status: number; body?: unknown; etag?: string }) {
    const requests: TransportRequest[] = [];
    const neo = new NeoClient({
      baseUrl: "https://api.test",
      transport: async (request) => {
        requests.push(request);
        const { status, body, etag } = reply(request);
        return {
          status,
          header: (name) => (name.toLowerCase() === "etag" ? (etag ?? null) : null),
          body: body === undefined ? "" : JSON.stringify(body),
        };
      },
    });
    return { api: createConfigApi(neo).configServers, requests };
  }

  it("lists with search and paging", async () => {
    const { api: servers, requests } = api(() => ({
      status: 200,
      body: { items: [server], page: 2, size: 5, totalCount: 6, totalPages: 2, hasNext: false },
    }));
    const page = await servers.list({ q: "web", page: 2, size: 5 });

    expect(requests[0]?.url).toBe("https://api.test/api/config/servers?q=web&page=2&size=5");
    expect(page.value?.items[0]?.hostName).toBe("web 01");
  });

  it("gets by unique key with an encoded segment and reads the row version", async () => {
    const { api: servers, requests } = api(() => ({ status: 200, body: server, etag: '"3"' }));
    const found = await servers.getByHostNameServerType("web 01", 1);

    expect(requests[0]?.url).toBe(
      "https://api.test/api/config/servers/by-host-name-server-type/web%2001/1",
    );
    expect(found.version).toBe(3);
  });

  it("updates and deletes with If-Match, mapping 412", async () => {
    const { api: servers, requests } = api((r) =>
      r.headers["If-Match"] === '"3"'
        ? { status: 200, body: { ...server, rowVersion: 4 } }
        : { status: 412, body: { code: "version_mismatch", detail: "stale" } },
    );
    const updated = await servers.update(7, toSaveConfigServerRequest(server), server.rowVersion);
    expect(updated.value?.rowVersion).toBe(4);
    expect(JSON.parse(requests[0]?.body ?? "{}")).toEqual({
      serverType: 1,
      hostName: "web 01",
      serverNo: null,
    });

    const stale = await servers.delete(7, 2);
    expect(requests[1]?.method).toBe("DELETE");
    expect(stale.error?.isVersionMismatch).toBe(true);

    await servers.update(7, { serverType: 1, hostName: "x" });
    expect(requests[2]?.headers["If-Match"]).toBeUndefined();
  });
});
