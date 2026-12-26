import { coverRect, loadImage, type Size } from "./photo";

export interface CompareCard {
  before: string;
  after: string;
  labels: { before: string; after: string };
  /** 맨 위 작은 글씨와 큰 제목 */
  kicker: string;
  title: string;
  /** 아래의 큰 글씨와 설명 */
  headline: string;
  footer: string;
}

const W = 1080;
const H = 1920;
const PAD = 72;

/** 전후 사진과 글로 9:16 이미지를 만든다. 색과 글꼴은 지금 테마(--neo-*)를 따른다. */
export async function drawCompareCard(card: CompareCard): Promise<Blob> {
  const css = getComputedStyle(document.documentElement);
  const token = (name: string, fallback: string) => css.getPropertyValue(name).trim() || fallback;
  const ink = token("--neo-color-text", "#111");
  const text = token("--neo-font-text", "system-ui, sans-serif");
  const display = token("--neo-font-display", text);
  const weight = token("--neo-font-display-weight", "700");
  const fonts = {
    kicker: `600 38px ${text}`,
    title: `${weight} 84px ${display}`,
    label: `600 34px ${text}`,
    headline: `${weight} 120px ${display}`,
    footer: `400 38px ${text}`,
  };
  const [before, after] = await Promise.all([
    loadImage(card.before),
    loadImage(card.after),
    // 화면에 아직 안 쓴 글자의 글꼴도 받아 둔다 (한글은 글자 묶음마다 파일이 나뉜다). 못 받으면 기본 글꼴
    ...Object.values(fonts).map((f) =>
      document.fonts?.load(f, card.title + card.headline + card.footer).catch(() => {}),
    ),
  ] as const);

  const canvas = document.createElement("canvas");
  canvas.width = W;
  canvas.height = H;
  const g = canvas.getContext("2d");
  if (!g) throw new Error("canvas");
  g.fillStyle = token("--neo-color-background", "#eee");
  g.fillRect(0, 0, W, H);

  const write = (value: string, font: string, y: number, color = ink) => {
    g.font = font;
    g.fillStyle = color;
    let line = value;
    while (line.length > 1 && g.measureText(line).width > W - PAD * 2)
      line = `${line.replace(/…$/, "").slice(0, -1)}…`;
    g.fillText(line, PAD, y);
  };
  write(card.kicker, fonts.kicker, 130, token("--neo-color-muted", "#444"));
  write(card.title, fonts.title, 236);

  // 세로 사진은 나란히, 가로 사진은 위아래로 놓아 덜 잘리게 한다
  const area = { x: PAD, y: 300, width: W - PAD * 2, height: 1200 };
  const gap = 16;
  const tall = before.height > before.width;
  const cell: Size = tall
    ? { width: (area.width - gap) / 2, height: Math.min(area.height, 1100) }
    : { width: area.width, height: (area.height - gap) / 2 };
  [before, after].forEach((image, i) => {
    const x = area.x + (tall ? i * (cell.width + gap) : 0);
    const y = area.y + (tall ? (area.height - cell.height) / 2 : i * (cell.height + gap));
    const r = coverRect({ width: image.naturalWidth, height: image.naturalHeight }, cell);
    const k = cell.width / r.size.width;
    g.save();
    g.beginPath();
    g.rect(x, y, cell.width, cell.height);
    g.clip();
    g.drawImage(image, x + r.x * k, y + r.y * k, r.width * k, r.height * k);
    g.restore();
    const label = i ? card.labels.after : card.labels.before;
    g.font = fonts.label;
    g.fillStyle = token("--neo-color-surface", "#fff");
    g.fillRect(x, y, g.measureText(label).width + 40, 62);
    g.fillStyle = ink;
    g.fillText(label, x + 20, y + 43);
  });

  write(card.headline, fonts.headline, 1670);
  write(card.footer, fonts.footer, 1760, token("--neo-color-muted", "#444"));
  return new Promise((resolve, reject) =>
    canvas.toBlob((b) => (b ? resolve(b) : reject(new Error("canvas"))), "image/jpeg", 0.92),
  );
}
