// 월드 패킷 런타임 — Neo.World.Protocol(C#) 의 WorldFrame · WorldWriter · WorldReader 와 같은 바이트를 만든다.
// 프레임: [u16 길이][u16 메시지 ID][본문 …], 모든 정수는 리틀 엔디언. 길이 = 메시지 ID(2) + 본문 → 최대 65535.
// docs/MMORPG_SERVER_DESIGN.md §5

/** 길이(2) + 메시지 ID(2). */
export const HEADER_SIZE = 4;
/** 길이 필드의 최댓값 (메시지 ID + 본문). */
export const MAX_FRAME_LENGTH = 0xffff;
/** 본문 최대 크기. */
export const MAX_BODY_SIZE = MAX_FRAME_LENGTH - 2;

/** 프로토콜 위반 (잘못된 본문 · 크기 초과). */
export class WorldProtocolError extends Error {
  override name = "WorldProtocolError";
}

const encoder = new TextEncoder();
const decoder = new TextDecoder("utf-8", { fatal: true });

/** 구조체 코덱 (생성 코드). */
export interface WorldStructCodec<T> {
  size(value: T): number;
  write(writer: WorldWriter, value: T): void;
  read(reader: WorldReader): T;
}

/** 메시지 코덱 (생성 코드). */
export interface WorldMessageCodec<T> extends WorldStructCodec<T> {
  readonly id: number;
  readonly name: string;
}

export function varUIntSize(value: number): number {
  const v = value >>> 0;
  if (v < 0x80) return 1;
  if (v < 0x4000) return 2;
  if (v < 0x200000) return 3;
  if (v < 0x10000000) return 4;
  return 5;
}

export function stringSize(value: string): number {
  const bytes = utf8Length(value);
  return varUIntSize(bytes) + bytes;
}

function utf8Length(value: string): number {
  let length = 0;
  for (let i = 0; i < value.length; i++) {
    const c = value.charCodeAt(i);
    if (c < 0x80) length += 1;
    else if (c < 0x800) length += 2;
    else if (c >= 0xd800 && c <= 0xdbff && i + 1 < value.length) {
      const next = value.charCodeAt(i + 1);
      if (next >= 0xdc00 && next <= 0xdfff) {
        length += 4;
        i++;
      } else length += 3; // 짝 없는 서로게이트 → U+FFFD (TextEncoder 와 같다)
    } else length += 3;
  }
  return length;
}

function checkRange(value: number, min: number, max: number, type: string): number {
  if (!Number.isInteger(value) || value < min || value > max) {
    throw new WorldProtocolError(`${type} 범위를 벗어난 값: ${value}`);
  }
  return value;
}

/** 본문 쓰기. 크기는 코덱의 size() 로 미리 계산한다. */
export class WorldWriter {
  private readonly view: DataView;
  private position: number;

  constructor(
    readonly buffer: Uint8Array,
    offset = 0,
  ) {
    this.view = new DataView(buffer.buffer, buffer.byteOffset, buffer.byteLength);
    this.position = offset;
  }

  get offset(): number {
    return this.position;
  }

  private take(count: number): number {
    if (this.position + count > this.buffer.length) {
      throw new WorldProtocolError(
        `쓰기 공간이 모자랍니다 (위치 ${this.position}, 필요 ${count}).`,
      );
    }
    const at = this.position;
    this.position += count;
    return at;
  }

  writeU8(value: number): void {
    this.view.setUint8(this.take(1), checkRange(value, 0, 0xff, "u8"));
  }

  writeBool(value: boolean): void {
    this.view.setUint8(this.take(1), value ? 1 : 0);
  }

  writeU16(value: number): void {
    this.view.setUint16(this.take(2), checkRange(value, 0, 0xffff, "u16"), true);
  }

  writeQ16(value: number): void {
    this.view.setUint16(this.take(2), checkRange(value, 0, 0xffff, "q16"), true);
  }

  writeU32(value: number): void {
    this.view.setUint32(this.take(4), checkRange(value, 0, 0xffffffff, "u32"), true);
  }

  writeI32(value: number): void {
    this.view.setInt32(this.take(4), checkRange(value, -0x80000000, 0x7fffffff, "i32"), true);
  }

  writeVarUInt(value: number): void {
    let v = checkRange(value, 0, 0xffffffff, "varint");
    while (v >= 0x80) {
      this.view.setUint8(this.take(1), (v & 0x7f) | 0x80);
      v = Math.floor(v / 128);
    }
    this.view.setUint8(this.take(1), v);
  }

  writeString(value: string): void {
    const bytes = encoder.encode(value);
    this.writeVarUInt(bytes.length);
    this.buffer.set(bytes, this.take(bytes.length));
  }

  writeBytes(value: Uint8Array): void {
    this.buffer.set(value, this.take(value.length));
  }
}

/** 본문 읽기. 본문이 모자라거나 값이 잘못되면 WorldProtocolError. */
export class WorldReader {
  private readonly view: DataView;
  private position = 0;

  constructor(readonly buffer: Uint8Array) {
    this.view = new DataView(buffer.buffer, buffer.byteOffset, buffer.byteLength);
  }

  get remaining(): number {
    return this.buffer.length - this.position;
  }

  private take(count: number): number {
    if (count < 0 || this.position + count > this.buffer.length) {
      throw new WorldProtocolError(`본문이 짧습니다 (위치 ${this.position}, 필요 ${count}).`);
    }
    const at = this.position;
    this.position += count;
    return at;
  }

  readU8(): number {
    return this.view.getUint8(this.take(1));
  }

  readBool(): boolean {
    const b = this.view.getUint8(this.take(1));
    if (b > 1) throw new WorldProtocolError(`bool 값이 0/1 이 아닙니다 (${b}).`);
    return b === 1;
  }

  readU16(): number {
    return this.view.getUint16(this.take(2), true);
  }

  readQ16(): number {
    return this.view.getUint16(this.take(2), true);
  }

  readU32(): number {
    return this.view.getUint32(this.take(4), true);
  }

  readI32(): number {
    return this.view.getInt32(this.take(4), true);
  }

  readVarUInt(): number {
    let result = 0;
    for (let shift = 0; shift < 35; shift += 7) {
      const b = this.view.getUint8(this.take(1));
      if (shift === 28 && b > 0x0f) throw new WorldProtocolError("varint 가 32비트를 넘습니다.");
      result += (b & 0x7f) * 2 ** shift;
      if (b < 0x80) return result;
    }
    throw new WorldProtocolError("varint 가 5바이트를 넘습니다.");
  }

  readString(): string {
    const count = this.readVarUInt();
    if (count > this.remaining) {
      throw new WorldProtocolError(
        `문자열 길이 ${count} 가 남은 본문 ${this.remaining}바이트보다 큽니다.`,
      );
    }
    const at = this.take(count);
    try {
      return decoder.decode(this.buffer.subarray(at, at + count));
    } catch {
      throw new WorldProtocolError("문자열이 올바른 UTF-8 이 아닙니다.");
    }
  }

  readList<T>(item: () => T): T[] {
    const count = this.readVarUInt();
    if (count > this.remaining) {
      throw new WorldProtocolError(
        `목록 개수 ${count} 가 남은 본문 ${this.remaining}바이트보다 큽니다.`,
      );
    }
    const list = new Array<T>(count);
    for (let i = 0; i < count; i++) list[i] = item();
    return list;
  }

  /** 본문을 다 읽었는지 확인한다. */
  ensureEnd(): void {
    if (this.remaining !== 0) {
      throw new WorldProtocolError(`본문 끝에 읽지 않은 ${this.remaining}바이트가 있습니다.`);
    }
  }
}

/** 메시지 하나를 프레임(헤더 + 본문)으로 만든다. */
export function encodeFrame<T>(codec: WorldMessageCodec<T>, message: T): Uint8Array {
  const body = codec.size(message);
  if (body > MAX_BODY_SIZE) {
    throw new WorldProtocolError(
      `${codec.name} 본문이 ${body}바이트로 최대 ${MAX_BODY_SIZE}바이트를 넘습니다.`,
    );
  }
  const frame = new Uint8Array(HEADER_SIZE + body);
  const view = new DataView(frame.buffer);
  view.setUint16(0, body + 2, true);
  view.setUint16(2, codec.id, true);
  const writer = new WorldWriter(frame, HEADER_SIZE);
  codec.write(writer, message);
  if (writer.offset !== frame.length) {
    throw new WorldProtocolError(`${codec.name}: size()=${body} 와 실제 쓴 크기가 다릅니다.`);
  }
  return frame;
}

/** 본문만 (헤더 없이) 만든다 — 골든 파일 비교 · 중계용. */
export function encodeBody<T>(codec: WorldStructCodec<T>, message: T): Uint8Array {
  const body = new Uint8Array(codec.size(message));
  const writer = new WorldWriter(body);
  codec.write(writer, message);
  return body;
}

/** 본문을 읽는다. 남는 바이트가 있으면 오류. */
export function decodeBody<T>(codec: WorldStructCodec<T>, body: Uint8Array): T {
  const reader = new WorldReader(body);
  const value = codec.read(reader);
  reader.ensureEnd();
  return value;
}

/** 받은 프레임 하나. */
export interface WorldFrame {
  id: number;
  body: Uint8Array;
}

/**
 * 받은 바이트(TCP 조각 · WebSocket 메시지)를 이어 붙여 프레임으로 자른다.
 * 프레임이 여러 조각에 걸쳐 오거나, 한 조각에 여러 프레임이 붙어 와도 된다.
 */
export class FrameDecoder {
  private pending = new Uint8Array(0);

  constructor(private readonly maxLength = MAX_FRAME_LENGTH) {}

  /** 바이트를 넣고, 완성된 프레임을 돌려준다. 잘못된 프레임이면 WorldProtocolError. */
  push(chunk: Uint8Array): WorldFrame[] {
    let data: Uint8Array;
    if (this.pending.length === 0) data = chunk;
    else {
      data = new Uint8Array(this.pending.length + chunk.length);
      data.set(this.pending, 0);
      data.set(chunk, this.pending.length);
    }

    const frames: WorldFrame[] = [];
    const view = new DataView(data.buffer, data.byteOffset, data.byteLength);
    let offset = 0;
    while (data.length - offset >= HEADER_SIZE) {
      const length = view.getUint16(offset, true);
      if (length < 2) throw new WorldProtocolError("프레임 길이가 2보다 작습니다.");
      if (length > this.maxLength)
        throw new WorldProtocolError(
          `프레임 길이 ${length} 가 최대 ${this.maxLength} 를 넘습니다.`,
        );
      if (data.length - offset < 2 + length) break;
      const id = view.getUint16(offset + 2, true);
      frames.push({ id, body: data.slice(offset + HEADER_SIZE, offset + 2 + length) });
      offset += 2 + length;
    }
    this.pending = data.slice(offset);
    return frames;
  }

  /** 아직 프레임이 되지 않은 바이트 수. */
  get buffered(): number {
    return this.pending.length;
  }
}

/** 16비트 양자화 — C# Q16 과 같은 반올림 (0.5 는 0 에서 먼 쪽). */
export const q16 = {
  encode(value: number, min: number, max: number): number {
    if (!(max > min)) throw new RangeError("max 가 min 보다 커야 합니다.");
    // C# 는 float(32비트)로 계산한다 → 단계마다 Math.fround 로 맞춘다
    const f = Math.fround;
    const t = f(f(f(value) - f(min)) / f(f(max) - f(min)));
    if (!(t > 0)) return 0;
    if (t >= 1) return 0xffff;
    return Math.round(f(t * 0xffff));
  },
  decode(value: number, min: number, max: number): number {
    return min + (value / 0xffff) * (max - min);
  },
};
