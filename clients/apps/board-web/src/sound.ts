/** 소리 파일 없이 그 자리에서 만드는 효과음. */
type Note = [hz: number, at: number, length: number];
type Sound = { wave: OscillatorType; volume: number; notes: Note[]; bend?: number };

const sounds = {
  tap: { wave: "sine", volume: 0.12, notes: [[520, 0, 0.06]], bend: 1.4 },
  pop: { wave: "sine", volume: 0.16, notes: [[330, 0, 0.09]], bend: 2 },
  turn: {
    wave: "triangle",
    volume: 0.2,
    notes: [
      [659, 0, 0.12],
      [988, 0.1, 0.2],
    ],
  },
  ding: {
    wave: "sine",
    volume: 0.3,
    notes: [
      [1568, 0, 0.7],
      [2637, 0, 0.4],
    ],
  },
  good: {
    wave: "triangle",
    volume: 0.2,
    notes: [
      [784, 0, 0.1],
      [1047, 0.08, 0.1],
      [1319, 0.16, 0.2],
    ],
  },
  bad: {
    wave: "triangle",
    volume: 0.2,
    notes: [
      [330, 0, 0.16],
      [247, 0.14, 0.26],
    ],
    bend: 0.85,
  },
  win: {
    wave: "triangle",
    volume: 0.22,
    notes: [
      [523, 0, 0.14],
      [659, 0.12, 0.14],
      [784, 0.24, 0.14],
      [1047, 0.36, 0.5],
      [1319, 0.36, 0.5],
    ],
  },
  end: {
    wave: "triangle",
    volume: 0.18,
    notes: [
      [659, 0, 0.18],
      [587, 0.16, 0.18],
      [523, 0.32, 0.4],
    ],
  },
} satisfies Record<string, Sound>;

const key = "neo-board-muted";
let muted = localStorage.getItem(key) === "1";
let context: AudioContext | undefined;

export const isMuted = () => muted;
export function setMuted(value: boolean) {
  muted = value;
  localStorage.setItem(key, value ? "1" : "0");
}

export function sound(name: keyof typeof sounds) {
  // 브라우저는 사람이 한 번 누르기 전에는 소리를 막는다
  if (muted || !navigator.userActivation?.hasBeenActive) return;
  context ??= new AudioContext();
  if (context.state === "suspended") void context.resume();
  const { wave, volume, notes, bend = 1 }: Sound = sounds[name];
  for (const [hz, at, length] of notes) {
    const start = context.currentTime + at;
    const tone = context.createOscillator();
    const gain = context.createGain();
    tone.type = wave;
    tone.frequency.setValueAtTime(hz, start);
    tone.frequency.exponentialRampToValueAtTime(hz * bend, start + length);
    gain.gain.setValueAtTime(0.0001, start);
    gain.gain.exponentialRampToValueAtTime(volume, start + 0.008);
    gain.gain.exponentialRampToValueAtTime(0.0001, start + length);
    tone.connect(gain).connect(context.destination);
    tone.start(start);
    tone.stop(start + length + 0.02);
  }
}

/** 어느 단추를 눌러도 톡 소리가 난다. */
export function listenForTaps() {
  document.addEventListener("click", (e) => {
    if ((e.target as Element).closest?.("button:not(:disabled), [role=button]")) sound("tap");
  });
}
