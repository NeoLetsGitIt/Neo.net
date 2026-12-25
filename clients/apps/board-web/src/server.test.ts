import { expect, test, vi } from "vitest";

vi.stubGlobal("window", {
  location: { origin: "http://web" },
  localStorage: { getItem: () => null },
});
const { normalizeServer, readServer, serverUrl } = await import("./server");

test("웹은 화면을 내준 서버를 쓴다", () => expect(serverUrl).toBe("http://web"));

test.each([
  ["192.168.0.10:5230", "http://192.168.0.10:5230"],
  [" http://192.168.0.10:5230/app/ ", "http://192.168.0.10:5230"],
  ["localhost:5230", "http://localhost:5230"],
  ["mypc:5230", "http://mypc:5230"],
  ["board.example.com", "https://board.example.com"],
  ["board.example.com:8443/app", "https://board.example.com:8443"],
  ["https://board.example.com", "https://board.example.com"],
  ["", null],
  ["ftp://board.example.com", null],
  ["http://", null],
])("주소 %j", (text, expected) => expect(normalizeServer(text)).toBe(expected));

test.each([
  ['{ "server": "192.168.0.10:5230" }', "http://192.168.0.10:5230"],
  ['{ "server": "" }', null],
  ['{ "server": 5 }', null],
  ["{}", null],
  ["null", null],
  ["{ server: }", null],
])("설정 파일 %s", (json, expected) => expect(readServer(json)).toBe(expected));
