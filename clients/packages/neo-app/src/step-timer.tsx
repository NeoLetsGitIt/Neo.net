import { useEffect, useState } from "react";

/** 한 단계의 남은 시간. 시각으로 재므로 화면이 꺼졌다 켜져도 맞다. 단계가 바뀌면 key 를 바꿔 새로 시작한다. */
export function StepTimer({
  seconds,
  moreSeconds = 60,
  labels,
}: {
  seconds: number;
  /** "더" 버튼을 한 번 누를 때 늘어나는 시간 */
  moreSeconds?: number;
  /** more 를 주면 시간을 늘리는 버튼이 생긴다. 시간이 다 된 뒤에 눌러도 다시 센다. */
  labels: { pause: string; resume: string; over: string; more?: string };
}) {
  const [total, setTotal] = useState(seconds);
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
  }, [running, total]);

  const more = () => {
    setTotal(total + moreSeconds);
    setLeft(left + moreSeconds);
    setRunning(true);
  };

  return (
    <div className="neo-timer">
      <strong role="timer">
        {Math.floor(left / 60)}:{String(left % 60).padStart(2, "0")}
      </strong>
      <div className="neo-timer-side">
        {left === 0 ? (
          <span role="status">{labels.over}</span>
        ) : (
          <button type="button" onClick={() => setRunning(!running)}>
            {running ? labels.pause : labels.resume}
          </button>
        )}
        {labels.more && (
          <button type="button" onClick={more}>
            {labels.more}
          </button>
        )}
      </div>
      <div className="neo-timer-bar">
        <i style={{ width: `${(left / Math.max(total, 1)) * 100}%` }} />
      </div>
    </div>
  );
}
