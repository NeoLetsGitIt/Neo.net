/** 비 오는 밤에 들르는 손님 여섯 (100×100, 가슴 위). 차례는 game.ts 의 `guests`. */
import { Face } from "./Face";

export const guestDrawings = [
  // 비옷 고양이
  <>
    <path d="M16 46 18 6 44 22ZM84 46 82 6 56 22Z" fill="#e0a21c" />
    <path d="M8 100Q6 16 50 14T92 100Z" fill="#ffc933" />
    <path d="M20 58Q22 28 50 28T80 58 50 86 20 58Z" fill="#fff3e0" />
    <path d="M40 30q10 12 20 0Z" fill="#f0a25c" />
    <path
      d="M22 60l-10-3M22 68l-10 3M78 60l10-3M78 68l10 3"
      stroke="#4b2b2b"
      strokeWidth="2.5"
      strokeLinecap="round"
    />
    <Face y={56} s={1.25} />
    <circle cx="50" cy="94" r="4" fill="#e0a21c" />
  </>,
  // 우산 개구리
  <>
    <path d="M4 40Q8 2 50 2t46 38q-12-8-23 0-12-8-23 0-12-8-23 0-11-8-23 0Z" fill="#ff6fae" />
    <path d="M27 40Q30 10 50 2 70 10 73 40q-12-8-23 0-12-8-23 0Z" fill="#ffb3d6" />
    <path d="M14 100q-2-20 16-24h40q18 4 16 24Z" fill="#3f9d52" />
    <circle cx="30" cy="42" r="14" fill="#6cc96a" />
    <circle cx="70" cy="42" r="14" fill="#6cc96a" />
    <ellipse cx="50" cy="64" rx="38" ry="25" fill="#6cc96a" />
    <circle cx="30" cy="41" r="8.5" fill="#fff" />
    <circle cx="70" cy="41" r="8.5" fill="#fff" />
    <circle cx="31" cy="42" r="4.6" fill="#4b2b2b" />
    <circle cx="69" cy="42" r="4.6" fill="#4b2b2b" />
    <path
      d="M30 66q20 16 40 0"
      fill="none"
      stroke="#2c6b38"
      strokeWidth="4"
      strokeLinecap="round"
    />
    <ellipse cx="22" cy="64" rx="5" ry="3.4" fill="#ff8f98" />
    <ellipse cx="78" cy="64" rx="5" ry="3.4" fill="#ff8f98" />
  </>,
  // 헤드폰 너구리
  <>
    <path d="M12 100q0-22 38-24 38 2 38 24Z" fill="#5a4ec2" />
    <circle cx="24" cy="28" r="12" fill="#6b5a55" />
    <circle cx="76" cy="28" r="12" fill="#6b5a55" />
    <ellipse cx="50" cy="52" rx="37" ry="33" fill="#a08a80" />
    <path
      d="M16 58q8-20 26-12l4 14q-16 16-30-2ZM84 58q-8-20-26-12l-4 14q16 16 30-2Z"
      fill="#54443f"
    />
    <ellipse cx="50" cy="69" rx="15" ry="12" fill="#f7ece2" />
    <circle cx="33" cy="55" r="5.4" fill="#fff" />
    <circle cx="67" cy="55" r="5.4" fill="#fff" />
    <circle cx="34" cy="55" r="3.3" fill="#231512" />
    <circle cx="66" cy="55" r="3.3" fill="#231512" />
    <ellipse cx="50" cy="63" rx="4.6" ry="3.4" fill="#231512" />
    <path
      d="M44 70q6 6 12 0"
      fill="none"
      stroke="#231512"
      strokeWidth="2.6"
      strokeLinecap="round"
    />
    <path d="M12 50Q12 8 50 8t38 42" fill="none" stroke="#6fcbf5" strokeWidth="7" />
    <rect x="4" y="42" width="15" height="26" rx="7" fill="#2f8fd0" />
    <rect x="81" y="42" width="15" height="26" rx="7" fill="#2f8fd0" />
  </>,
  // 목도리 토끼
  <>
    <path d="M30 40Q14 2 28 0t16 36ZM70 40Q86 2 72 0T56 36Z" fill="#fff" />
    <path d="M32 34Q22 8 29 7t10 26ZM68 34Q78 8 71 7T61 33Z" fill="#ffb3c8" />
    <path d="M14 100q0-20 36-22 36 2 36 22Z" fill="#e9dff5" />
    <ellipse cx="50" cy="55" rx="34" ry="29" fill="#fff" />
    <Face y={54} s={1.3} />
    <path d="M18 76q32 16 64 0l3 11q-35 17-70 0Z" fill="#ff4f7d" />
    <path d="M62 86l16-3 4 17H64Z" fill="#d9335f" />
  </>,
  // 털모자 곰
  <>
    <circle cx="20" cy="40" r="12" fill="#8a5a35" />
    <circle cx="80" cy="40" r="12" fill="#8a5a35" />
    <path d="M10 100q0-24 40-26 40 2 40 26Z" fill="#2f9f8a" />
    <ellipse cx="50" cy="58" rx="37" ry="31" fill="#a9713f" />
    <ellipse cx="50" cy="70" rx="17" ry="13" fill="#f3d9b5" />
    <circle cx="35" cy="56" r="4.4" fill="#2f1c12" />
    <circle cx="65" cy="56" r="4.4" fill="#2f1c12" />
    <ellipse cx="50" cy="65" rx="5.4" ry="4" fill="#2f1c12" />
    <path
      d="M44 72q6 6 12 0"
      fill="none"
      stroke="#2f1c12"
      strokeWidth="2.8"
      strokeLinecap="round"
    />
    <path d="M18 40Q18 10 50 10t32 30Z" fill="#e5442f" />
    <path d="M14 34h72v13H14Z" fill="#fff1d8" />
    <circle cx="50" cy="9" r="8" fill="#fff1d8" />
  </>,
  // 나비넥타이 펭귄
  <>
    <path d="M8 100Q4 6 50 6t42 94Z" fill="#2b3a7a" />
    <path d="M24 100Q14 60 24 42 38 28 50 42 62 28 76 42 86 60 76 100Z" fill="#fff" />
    <circle cx="36" cy="50" r="4.6" fill="#231512" />
    <circle cx="64" cy="50" r="4.6" fill="#231512" />
    <circle cx="37.4" cy="48.4" r="1.6" fill="#fff" />
    <circle cx="65.4" cy="48.4" r="1.6" fill="#fff" />
    <ellipse cx="27" cy="59" rx="5" ry="3.4" fill="#ff8f98" />
    <ellipse cx="73" cy="59" rx="5" ry="3.4" fill="#ff8f98" />
    <path d="M40 56q10-7 20 0-10 14-20 0Z" fill="#ff9d2e" />
    <path d="M50 82 30 72v20ZM50 82l20-10v20Z" fill="#ff4f7d" />
    <circle cx="50" cy="82" r="5" fill="#d9335f" />
  </>,
];
