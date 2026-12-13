/** 목록 응답 (서버 PagedResult — 생성 목록 API 와 같은 모양). */
export interface ApiPage<T> {
  items: T[];
  page: number;
  size: number;
  totalCount: number;
  totalPages: number;
  hasNext: boolean;
}

type QueryValue = string | number | boolean | Date | null | undefined;

/**
 * 쿼리 문자열 — 값이 없으면(undefined · null) 빼고, 배열은 같은 이름을 반복한다 (서버의 `in` 거르기).
 * 시각은 ISO(UTC), bool 은 소문자. C# NeoQuery 와 같은 규칙.
 */
export class NeoQuery {
  private readonly parts: string[] = [];

  add(name: string, value: QueryValue): this {
    const text = NeoQuery.format(value);
    if (text !== undefined)
      this.parts.push(`${encodeURIComponent(name)}=${encodeURIComponent(text)}`);
    return this;
  }

  addEach(name: string, values: readonly QueryValue[] | null | undefined): this {
    for (const value of values ?? []) this.add(name, value);
    return this;
  }

  toString(): string {
    return this.parts.join("&");
  }

  /** 경로 뒤에 붙인다 ("api/notes" → "api/notes?q=a"). */
  appendTo(path: string): string {
    return this.parts.length === 0
      ? path
      : `${path}${path.includes("?") ? "&" : "?"}${this.toString()}`;
  }

  static format(value: QueryValue): string | undefined {
    if (value === undefined || value === null) return undefined;
    if (value instanceof Date) return value.toISOString();
    return String(value);
  }
}
