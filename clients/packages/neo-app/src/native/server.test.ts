import { expect, test } from "vitest";
import { parseServer } from "./server";

test("서버 주소를 짧게 적어도 받는다", () => {
  expect(parseServer(" 192.168.0.10:5220 ")).toBe("http://192.168.0.10:5220");
  expect(parseServer("http://192.168.0.10:5220/app/")).toBe("http://192.168.0.10:5220");
  expect(parseServer("https://home.example")).toBe("https://home.example");
  expect(parseServer("")).toBeUndefined();
  expect(parseServer("집 컴퓨터")).toBeUndefined();
});
