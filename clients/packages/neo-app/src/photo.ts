/** 사진 한 장을 읽고, 줄이고, 다른 사진의 구도에 맞춰 자르는 함수. 화면 부품(ShotCamera · PhotoAlign)이 함께 쓴다. */

export interface Size {
  width: number;
  height: number;
}

export interface Photo extends Size {
  /** data:image/jpeg;base64,… */
  url: string;
}

/** 틀 안에서 사진을 옮기고 키운 정도. x · y 는 틀 크기에 대한 비율, zoom 1 이면 틀을 꼭 채운다. */
export interface Align {
  x: number;
  y: number;
  zoom: number;
}

export const CENTER: Align = { x: 0, y: 0, zoom: 1 };

/** 긴 쪽이 edge 를 넘지 않게 줄인 크기. 키우지는 않는다. */
export function fitWithin({ width, height }: Size, edge: number): Size {
  const k = Math.min(1, edge / Math.max(width, height));
  return { width: Math.max(1, Math.round(width * k)), height: Math.max(1, Math.round(height * k)) };
}

/**
 * frame 과 같은 비율의 틀을 source 로 채울 때 그릴 자리 (CSS 의 object-fit: cover + translate + scale 과 같다).
 * 결과 크기는 frame 이하이고, 원본보다 크게 늘리지 않는다.
 */
export function coverRect(source: Size, frame: Size, align: Align = CENTER) {
  const f = Math.min(1, source.width / frame.width, source.height / frame.height);
  const size = { width: Math.round(frame.width * f), height: Math.round(frame.height * f) };
  const k = Math.max(size.width / source.width, size.height / source.height) * align.zoom;
  const width = source.width * k;
  const height = source.height * k;
  return {
    size,
    x: size.width / 2 - width / 2 + align.x * size.width,
    y: size.height / 2 - height / 2 + align.y * size.height,
    width,
    height,
  };
}

function toPhoto(size: Size, draw: (g: CanvasRenderingContext2D) => void): Photo {
  const canvas = document.createElement("canvas");
  canvas.width = size.width;
  canvas.height = size.height;
  const g = canvas.getContext("2d");
  if (!g) throw new Error("canvas");
  draw(g);
  return { url: canvas.toDataURL("image/jpeg", 0.85), ...size };
}

/** source 를 frame 의 구도로 잘라 새 사진을 만든다. */
export function cropToFrame(
  source: CanvasImageSource,
  sourceSize: Size,
  frame: Size,
  align?: Align,
): Photo {
  const r = coverRect(sourceSize, frame, align);
  return toPhoto(r.size, (g) => g.drawImage(source, r.x, r.y, r.width, r.height));
}

/** 사진 파일을 JPEG 으로 다시 그린다. 찍은 장소 같은 사진 정보(EXIF)는 빠지고 방향은 바로 선다. */
export async function readPhoto(
  file: Blob,
  resize: (size: Size) => Size = (s) => s,
): Promise<Photo> {
  const image = await createImageBitmap(file);
  try {
    const size = resize(image);
    return toPhoto(size, (g) => g.drawImage(image, 0, 0, size.width, size.height));
  } finally {
    image.close();
  }
}

export async function loadImage(url: string): Promise<HTMLImageElement> {
  const image = new Image();
  image.src = url;
  await image.decode();
  return image;
}

/** 기록에 남길 작은 사본. */
export async function shrinkPhoto(photo: Photo, edge: number): Promise<Photo> {
  if (Math.max(photo.width, photo.height) <= edge) return photo;
  const size = fitWithin(photo, edge);
  const image = await loadImage(photo.url);
  return toPhoto(size, (g) => g.drawImage(image, 0, 0, size.width, size.height));
}
