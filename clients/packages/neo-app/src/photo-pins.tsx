import type { Photo } from "./photo";

export interface Pin {
  id: number;
  /** 사진의 픽셀 좌표 */
  x: number;
  y: number;
  label: string;
  done?: boolean;
}

/** 가까이 붙은 핀을 서로 겹치지 않게 벌린다 (사진 너비에 대한 비율 gap 만큼). */
export function spreadPins<T extends { x: number; y: number }>(
  pins: readonly T[],
  photo: { width: number; height: number },
  gap = 0.12,
): T[] {
  const min = photo.width * gap;
  const edge = min / 2;
  const inside = (v: number, max: number) =>
    Math.min(Math.max(v, edge), Math.max(max - edge, edge));
  const placed: T[] = [];
  for (const pin of pins) {
    const start = { x: inside(pin.x, photo.width), y: inside(pin.y, photo.height) };
    let best = start;
    // 제자리에서 시작해 조금씩 멀어지며 빈 곳을 찾는다
    search: for (let ring = 0; ring <= 8; ring++)
      for (let turn = 0; turn < 12; turn++) {
        const angle = (turn * Math.PI) / 6;
        const spot = {
          x: inside(start.x + Math.cos(angle) * ring * min * 0.5, photo.width),
          y: inside(start.y + Math.sin(angle) * ring * min * 0.5, photo.height),
        };
        if (placed.every((p) => Math.hypot(p.x - spot.x, p.y - spot.y) >= min)) {
          best = spot;
          break search;
        }
      }
    placed.push({ ...pin, ...best });
  }
  return placed;
}

/** 사진 위의 번호 핀. 번호는 pins 의 순서다. */
export function PhotoPins({
  photo,
  alt,
  pins,
  onPick,
}: {
  photo: Photo;
  alt: string;
  pins: readonly Pin[];
  onPick: (id: number) => void;
}) {
  return (
    <div className="neo-pins">
      <img src={photo.url} alt={alt} width={photo.width} height={photo.height} />
      {spreadPins(pins, photo).map((p, i) => (
        <button
          key={p.id}
          type="button"
          className={p.done ? "neo-pin neo-pin-done" : "neo-pin"}
          style={{ left: `${(p.x / photo.width) * 100}%`, top: `${(p.y / photo.height) * 100}%` }}
          aria-label={`${i + 1}. ${p.label}`}
          onClick={() => onPick(p.id)}
        >
          <span>{p.done ? "✓" : i + 1}</span>
        </button>
      ))}
    </div>
  );
}
