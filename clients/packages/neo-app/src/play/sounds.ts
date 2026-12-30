import { savedValue } from "./saved-value";

type Note = [hz: number, at: number, length: number];

/** 음 여럿을 이어 만든 효과음. `bend` 는 음마다 끝날 때의 높이 (1 보다 크면 올라간다). */
export interface Sound {
  wave: OscillatorType;
  volume: number;
  notes: Note[];
  bend?: number;
}

export interface Sounds<Name extends string> {
  /** `pitch` 는 높이의 배수. 이어서 잘할 때 조금씩 올리면 신이 난다. */
  play(name: Name, pitch?: number): void;
  isMuted(): boolean;
  setMuted(value: boolean): void;
}

/** 소리 파일 없이 그 자리에서 만드는 효과음. 끈 것은 `key` 로 기기에 기억한다. */
export function createSounds<Name extends string>(
  sounds: Record<Name, Sound>,
  key: string,
): Sounds<Name> {
  const saved = savedValue(key, (raw) => (typeof raw === "boolean" ? raw : null));
  let muted = saved.load() ?? false;
  let context: AudioContext | undefined;

  return {
    isMuted: () => muted,
    setMuted(value) {
      muted = value;
      saved.save(value);
    },
    play(name, pitch = 1) {
      // 브라우저는 사람이 한 번 누르기 전에는 소리를 막는다
      if (muted || !navigator.userActivation?.hasBeenActive) return;
      context ??= new AudioContext();
      if (context.state === "suspended") void context.resume();
      const { wave, volume, notes, bend = 1 } = sounds[name];
      for (const [hz, at, length] of notes) {
        const start = context.currentTime + at;
        const tone = context.createOscillator();
        const gain = context.createGain();
        tone.type = wave;
        tone.frequency.setValueAtTime(hz * pitch, start);
        tone.frequency.exponentialRampToValueAtTime(hz * pitch * bend, start + length);
        gain.gain.setValueAtTime(0.0001, start);
        gain.gain.exponentialRampToValueAtTime(volume, start + 0.008);
        gain.gain.exponentialRampToValueAtTime(0.0001, start + length);
        tone.connect(gain).connect(context.destination);
        tone.start(start);
        tone.stop(start + length + 0.02);
      }
    },
  };
}
