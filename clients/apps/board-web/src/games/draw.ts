/** t(밀리초)일 때 공의 자리. 끝까지 갔으면 마지막 자리. */
export function ballAt(path: number[], t: number, frameMs: number): [number, number] {
  const last = path.length / 2 - 1;
  const frame = Math.min(last, Math.max(0, t / frameMs));
  const i = Math.min(last, Math.floor(frame));
  const j = Math.min(last, i + 1);
  const mix = (axis: number) => {
    const from = path[i * 2 + axis] ?? 0;
    return (from + ((path[j * 2 + axis] ?? from) - from) * (frame - i)) / 10;
  };
  return [mix(0), mix(1)];
}

/** 꺾은선을 done(0~1)만큼 간 자리까지의 점들. */
export function travel(points: [number, number][], done: number): [number, number][] {
  const lengths = points
    .slice(1)
    .map((p, i) => Math.abs(p[0] - (points[i]?.[0] ?? 0)) + Math.abs(p[1] - (points[i]?.[1] ?? 0)));
  let left = lengths.reduce((a, b) => a + b, 0) * Math.min(1, Math.max(0, done));
  const passed = points.slice(0, 1);
  for (const [i, length] of lengths.entries()) {
    const from = points[i] as [number, number];
    const to = points[i + 1] as [number, number];
    if (left < length) {
      const k = left / length;
      passed.push([from[0] + (to[0] - from[0]) * k, from[1] + (to[1] - from[1]) * k]);
      break;
    }
    passed.push(to);
    left -= length;
  }
  return passed;
}
