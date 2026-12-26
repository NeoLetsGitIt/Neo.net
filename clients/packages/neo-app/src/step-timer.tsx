import { useEffect, useState } from "react";

/** 한 단계의 남은 시간. 시각으로 재므로 화면이 꺼졌다 켜져도 맞다. 단계가 바뀌면 key 를 바꿔 새로 시작한다. */
export function StepTimer({
  seconds,
  labels,
}: {
  seconds: number;
  labels: { pause: string; resume: string; over: string };
}) {
  const [left, setLeft] = useState(seconds);
  const [running, setRunning] = useState(true);
  // biome-ignore lint/correctness/useExhaustiveDependencies: 시작한 순간의 남은 시간에서 센다
  useEffect(() => {
    if (!running) return;
    const end = Date.now() + left * 1000;
    const id = setInterval(() => {
      const now = Math.max(0, Math.ceil((end - Date.now()) / 1000));
      setLeft(now);
      if (now === 0) setRunning(false);
    }, 250);
    return () => clearInterval(id);
  }, [running]);

  return (
    <div className="neo-timer">
      <strong role="timer">
        {Math.floor(left / 60)}:{String(left % 60).padStart(2, "0")}
      </strong>
      {left === 0 ? (
        <span role="status">{labels.over}</span>
      ) : (
        <button type="button" onClick={() => setRunning(!running)}>
          {running ? labels.pause : labels.resume}
        </button>
      )}
      <div className="neo-timer-bar">
        <i style={{ width: `${(left / Math.max(seconds, 1)) * 100}%` }} />
      </div>
    </div>
  );
}
