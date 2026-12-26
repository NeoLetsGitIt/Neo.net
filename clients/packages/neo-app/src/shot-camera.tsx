import { type CSSProperties, type ReactNode, useEffect, useRef, useState } from "react";
import { useBackToClose } from "./back-to-close";
import { type Align, CENTER, cropToFrame, loadImage, type Photo, type Size } from "./photo";

/** 페이지 안에 카메라 화면을 띄울 수 있는가. 보안 주소(https · localhost · 앱)에서만 된다. */
export const canUseCamera = () => !!globalThis.navigator?.mediaDevices?.getUserMedia;

const frameStyle = ({ width, height }: Size) =>
  ({ "--w": width, "--h": height, aspectRatio: `${width} / ${height}` }) as CSSProperties;

function OpacitySlider(props: { label: string; value: number; onChange: (v: number) => void }) {
  return (
    <label className="neo-shot-slider">
      {props.label}
      <input
        type="range"
        min={0}
        max={0.9}
        step={0.05}
        value={props.value}
        onChange={(e) => props.onChange(Number(e.target.value))}
      />
    </label>
  );
}

export interface ShotCameraProps {
  /** 전에 찍은 사진. 카메라 화면 위에 흐리게 겹쳐 같은 구도로 맞추게 하고, 그 비율로 잘라 찍는다. */
  ghost?: Photo;
  /** 결과 크기를 정한다 (ghost 가 없을 때). 기본은 카메라가 준 크기 그대로. */
  resize?: (size: Size) => Size;
  onShot: (photo: Photo) => void;
  onCancel: () => void;
  /** 카메라를 못 열었을 때 (권한 거부 · 카메라 없음). 화면은 파일 고르기로 바꿔 준다. */
  onError: (error: unknown) => void;
  labels: { shoot: string; cancel: string; ghost: string; hint?: ReactNode };
}

/** 페이지 안의 카메라. ghost 를 주면 전후 비교 사진을 같은 자리에서 찍을 수 있다. */
export function ShotCamera({ ghost, resize, onShot, onCancel, onError, labels }: ShotCameraProps) {
  const video = useRef<HTMLVideoElement>(null);
  const [size, setSize] = useState<Size>();
  const [opacity, setOpacity] = useState(0.45);
  useBackToClose(onCancel);
  const failed = useRef(onError);
  failed.current = onError;
  const long = 2560;
  const short = ghost
    ? Math.round((long * Math.min(ghost.width, ghost.height)) / Math.max(ghost.width, ghost.height))
    : 1920;

  useEffect(() => {
    let stream: MediaStream | undefined;
    let closed = false;
    const stop = () => {
      for (const track of stream?.getTracks() ?? []) track.stop();
    };
    (async () => {
      try {
        // 폰은 세워 들어도 가로 기준으로 고르므로 긴 쪽을 width 로 준다
        stream = await navigator.mediaDevices.getUserMedia({
          audio: false,
          video: {
            facingMode: { ideal: "environment" },
            width: { ideal: long },
            height: { ideal: short },
          },
        });
        if (closed) return stop();
        if (video.current) {
          video.current.srcObject = stream;
          await video.current.play();
        }
      } catch (error) {
        if (!closed) failed.current(error);
      }
    })();
    return () => {
      closed = true;
      stop();
    };
  }, [short]);

  const measure = (v: HTMLVideoElement) =>
    v.videoWidth && setSize({ width: v.videoWidth, height: v.videoHeight });

  function shoot() {
    const v = video.current;
    if (!v?.videoWidth) return;
    const from = { width: v.videoWidth, height: v.videoHeight };
    onShot(cropToFrame(v, from, ghost ?? resize?.(from) ?? from));
  }

  return (
    <div className="neo-shot" role="dialog" aria-modal="true" aria-label={labels.shoot}>
      <div className="neo-shot-frame" style={frameStyle(ghost ?? size ?? { width: 3, height: 4 })}>
        <video
          ref={video}
          playsInline
          muted
          onLoadedMetadata={(e) => measure(e.currentTarget)}
          onResize={(e) => measure(e.currentTarget)}
        />
        {ghost && <img className="neo-shot-ghost" src={ghost.url} alt="" style={{ opacity }} />}
      </div>
      <div className="neo-shot-tools">
        {labels.hint && <p>{labels.hint}</p>}
        {ghost && <OpacitySlider label={labels.ghost} value={opacity} onChange={setOpacity} />}
        <div className="neo-shot-buttons">
          <button type="button" onClick={onCancel}>
            {labels.cancel}
          </button>
          <button
            type="button"
            className="neo-shutter"
            aria-label={labels.shoot}
            disabled={!size}
            onClick={shoot}
          />
          <span />
        </div>
      </div>
    </div>
  );
}

export interface PhotoAlignProps {
  /** 맞출 구도 (전에 찍은 사진). */
  ghost: Photo;
  photo: Photo;
  onDone: (photo: Photo) => void;
  onCancel: () => void;
  labels: { done: string; cancel: string; ghost: string; zoom: string; hint?: ReactNode };
}

/** 카메라 화면을 못 띄우는 곳에서, 이미 찍은 사진을 끌고 키워 전에 찍은 사진에 맞춘다. */
export function PhotoAlign({ ghost, photo, onDone, onCancel, labels }: PhotoAlignProps) {
  const [align, setAlign] = useState<Align>(CENTER);
  useBackToClose(onCancel);
  const from = useRef<{ x: number; y: number; align: Align }>(undefined);
  const [opacity, setOpacity] = useState(0.45);

  return (
    <div className="neo-shot" role="dialog" aria-modal="true" aria-label={labels.done}>
      <div
        className="neo-shot-frame neo-shot-drag"
        style={frameStyle(ghost)}
        onPointerDown={(e) => {
          e.currentTarget.setPointerCapture(e.pointerId);
          from.current = { x: e.clientX, y: e.clientY, align };
        }}
        onPointerMove={(e) => {
          const start = from.current;
          if (!start) return;
          const box = e.currentTarget.getBoundingClientRect();
          setAlign({
            zoom: align.zoom,
            x: start.align.x + (e.clientX - start.x) / box.width,
            y: start.align.y + (e.clientY - start.y) / box.height,
          });
        }}
        onPointerUp={() => {
          from.current = undefined;
        }}
        onPointerCancel={() => {
          from.current = undefined;
        }}
      >
        <img
          src={photo.url}
          alt=""
          draggable={false}
          style={{
            transform: `translate(${align.x * 100}%, ${align.y * 100}%) scale(${align.zoom})`,
          }}
        />
        <img className="neo-shot-ghost" src={ghost.url} alt="" style={{ opacity }} />
      </div>
      <div className="neo-shot-tools">
        {labels.hint && <p>{labels.hint}</p>}
        <OpacitySlider label={labels.ghost} value={opacity} onChange={setOpacity} />
        <label className="neo-shot-slider">
          {labels.zoom}
          <input
            type="range"
            min={0.6}
            max={3}
            step={0.02}
            value={align.zoom}
            onChange={(e) => setAlign({ ...align, zoom: Number(e.target.value) })}
          />
        </label>
        <div className="neo-shot-buttons">
          <button type="button" onClick={onCancel}>
            {labels.cancel}
          </button>
          <button
            type="button"
            onClick={async () =>
              onDone(cropToFrame(await loadImage(photo.url), photo, ghost, align))
            }
          >
            {labels.done}
          </button>
        </div>
      </div>
    </div>
  );
}
