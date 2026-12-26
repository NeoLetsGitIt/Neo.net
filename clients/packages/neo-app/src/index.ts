/**
 * @neo/app — 작은 앱에서 바로 쓰는 화면 부품: 사진 찍기 · 전후 비교 · 번호 핀 · 단계 타이머.
 * 문구는 labels 로 받고, 모양은 "@neo/app/style.css" (색 · 글꼴 · 모서리는 서버 테마 --neo-* 를 따른다).
 * 서버 연결과 공유 창은 "@neo/app/native" (Capacitor 앱과 웹에서 같은 코드).
 */
export { useBackToClose } from "./back-to-close";
export { BeforeAfter, type BeforeAfterProps } from "./before-after";
export { type CompareCard, drawCompareCard } from "./compare-card";
export {
  type Align,
  coverRect,
  cropToFrame,
  fitWithin,
  loadImage,
  type Photo,
  readPhoto,
  type Size,
  shrinkPhoto,
} from "./photo";
export { PhotoPins, type Pin, spreadPins } from "./photo-pins";
export {
  canUseCamera,
  PhotoAlign,
  type PhotoAlignProps,
  ShotCamera,
  type ShotCameraProps,
} from "./shot-camera";
export { StepTimer } from "./step-timer";
