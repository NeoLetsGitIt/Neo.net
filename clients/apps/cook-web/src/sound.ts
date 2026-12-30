import { createSounds } from "@neo/app/play";

export const sounds = createSounds(
  {
    pull: { wave: "sine", volume: 0.14, notes: [[330, 0, 0.09]], bend: 1.9 },
    place: { wave: "sine", volume: 0.1, notes: [[420, 0, 0.06]], bend: 0.8 },
    merge: {
      wave: "triangle",
      volume: 0.2,
      notes: [
        [523, 0, 0.09],
        [784, 0.07, 0.16],
      ],
    },
    dish: {
      wave: "triangle",
      volume: 0.22,
      notes: [
        [523, 0, 0.12],
        [659, 0.1, 0.12],
        [784, 0.2, 0.12],
        [1047, 0.3, 0.45],
      ],
    },
    serve: {
      wave: "sine",
      volume: 0.24,
      notes: [
        [1568, 0, 0.5],
        [2349, 0.02, 0.35],
      ],
    },
    double: {
      wave: "sine",
      volume: 0.14,
      notes: [
        [330, 0, 0.09],
        [440, 0.08, 0.1],
      ],
      bend: 1.9,
    },
    ready: {
      wave: "sine",
      volume: 0.16,
      notes: [
        [1319, 0, 0.22],
        [1760, 0.12, 0.4],
      ],
    },
    coins: {
      wave: "square",
      volume: 0.05,
      notes: [
        [1568, 0, 0.06],
        [2093, 0.06, 0.14],
      ],
    },
    level: {
      wave: "triangle",
      volume: 0.2,
      notes: [
        [784, 0, 0.1],
        [988, 0.09, 0.1],
        [1175, 0.18, 0.1],
        [1568, 0.27, 0.4],
      ],
    },
    no: { wave: "triangle", volume: 0.16, notes: [[240, 0, 0.16]], bend: 0.8 },
  },
  "neo-cook-muted",
);
