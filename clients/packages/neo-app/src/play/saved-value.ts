export interface SavedValue<T> {
  load(): T | null;
  save(value: T): void;
  clear(): void;
}

/**
 * 이 기기의 localStorage 에 값 하나를 둔다. 저장소가 막혔거나 가득 차도 게임은 멈추지 않는다.
 * `read` 는 저장된 것을 검사해 고친다 — 못 쓸 값이면 null (예전 판 · 손으로 고친 값).
 */
export function savedValue<T>(key: string, read: (raw: unknown) => T | null): SavedValue<T> {
  return {
    load() {
      try {
        const text = localStorage.getItem(key);
        return text === null ? null : read(JSON.parse(text));
      } catch {
        return null;
      }
    },
    save(value) {
      try {
        localStorage.setItem(key, JSON.stringify(value));
      } catch {
        // 저장하지 못해도 계속 한다
      }
    },
    clear() {
      try {
        localStorage.removeItem(key);
      } catch {
        // 지울 것이 없다
      }
    },
  };
}
