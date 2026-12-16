import { describe, expect, it } from "vitest";
import {
  encodeFrame,
  FrameDecoder,
  MoveInput,
  Ping,
  q16,
  stringSize,
  varUIntSize,
  WorldProtocolError,
  WorldReader,
  WorldWriter,
} from "./index";

describe("varint", () => {
  const cases: [number, number[]][] = [
    [0, [0x00]],
    [127, [0x7f]],
    [128, [0x80, 0x01]],
    [16384, [0x80, 0x80, 0x01]],
    [4294967295, [0xff, 0xff, 0xff, 0xff, 0x0f]],
  ];
  for (const [value, bytes] of cases) {
    it(`${value}`, () => {
      const buffer = new Uint8Array(5);
      const writer = new WorldWriter(buffer);
      writer.writeVarUInt(value);
      expect([...buffer.subarray(0, writer.offset)]).toEqual(bytes);
      expect(varUIntSize(value)).toBe(bytes.length);
      expect(new WorldReader(new Uint8Array(bytes)).readVarUInt()).toBe(value);
    });
  }

  it("32비트를 넘으면 오류", () => {
    expect(() =>
      new WorldReader(new Uint8Array([0xff, 0xff, 0xff, 0xff, 0x1f])).readVarUInt(),
    ).toThrow(WorldProtocolError);
  });
});

describe("값 검사", () => {
  it("범위를 벗어난 정수는 쓰지 않는다", () => {
    const writer = new WorldWriter(new Uint8Array(8));
    expect(() => writer.writeU8(256)).toThrow(WorldProtocolError);
    expect(() => writer.writeU16(-1)).toThrow(WorldProtocolError);
    expect(() => writer.writeU32(1.5)).toThrow(WorldProtocolError);
  });

  it("잘못된 UTF-8 · 짧은 본문 · 큰 목록 개수", () => {
    expect(() => new WorldReader(new Uint8Array([3, 0xc3, 0x28, 0x41])).readString()).toThrow(
      WorldProtocolError,
    );
    expect(() => new WorldReader(new Uint8Array([1, 2])).readU32()).toThrow(WorldProtocolError);
    expect(() => new WorldReader(new Uint8Array([0xe8, 0x07])).readList(() => 0)).toThrow(
      WorldProtocolError,
    );
  });

  it("문자열 크기는 UTF-8 바이트 수 (서로게이트 쌍 = 4바이트)", () => {
    expect(stringSize("a")).toBe(2);
    expect(stringSize("한")).toBe(4);
    expect(stringSize("👋")).toBe(5);
  });
});

describe("FrameDecoder", () => {
  const a = encodeFrame(Ping, { clientTime: 1 });
  const b = encodeFrame(MoveInput, { seq: 2, x: 0, z: 0, yaw: 0, flags: 0 });
  const all = new Uint8Array([...a, ...b]);

  it("한 조각에 붙어 온 프레임", () => {
    const frames = new FrameDecoder().push(all);
    expect(frames.map((f) => f.id)).toEqual([Ping.id, MoveInput.id]);
  });

  it("1바이트씩 쪼개져 온 프레임", () => {
    const decoder = new FrameDecoder();
    const ids: number[] = [];
    for (const byte of all) ids.push(...decoder.push(new Uint8Array([byte])).map((f) => f.id));
    expect(ids).toEqual([Ping.id, MoveInput.id]);
    expect(decoder.buffered).toBe(0);
  });

  it("길이 상한 · 잘못된 길이", () => {
    expect(() => new FrameDecoder(64).push(new Uint8Array([0x00, 0x01, 0x01, 0x00]))).toThrow(
      WorldProtocolError,
    );
    expect(() => new FrameDecoder().push(new Uint8Array([0x01, 0x00, 0x00, 0x00]))).toThrow(
      WorldProtocolError,
    );
  });
});

describe("q16", () => {
  it("C# Q16 과 같은 값", () => {
    expect(q16.encode(-5, 0, 1000)).toBe(0);
    expect(q16.encode(2000, 0, 1000)).toBe(65535);
    expect(q16.encode(500, 0, 1000)).toBe(32768);
    expect(q16.decode(q16.encode(123.4, 0, 1000), 0, 1000)).toBeCloseTo(123.4, 1);
  });
});
