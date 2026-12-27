import { type ReactNode, useState } from "react";
import type { GameProps, RoomPlayer } from "../types";
import { Avatar, Btn, Modal } from "../ui";

/** 둘이 두는 게임(체스 · 장기 · 바둑)이 함께 쓰는 조각들. */

/** 두 사람이 어느 쪽인지와 한 줄 설명. */
export function Sides(props: {
  players: RoomPlayer[];
  you: number;
  now: number[];
  side: (seat: number) => ReactNode;
}) {
  return (
    <div className="status-line">
      {props.players.map((p, i) => (
        <span key={p.userId} className={props.now.includes(i) ? "now" : ""}>
          <Avatar seat={i} />
          <b>{i === props.you ? "나" : p.name}</b>
          {props.side(i)}
        </span>
      ))}
    </div>
  );
}

/** 무승부 제안(offer 를 줄 때만)과 기권. 기권은 한 번 더 묻는다. */
export function Quit(props: {
  you: number;
  offer?: number;
  act: GameProps<unknown>["act"];
  children?: ReactNode;
}) {
  const [asking, setAsking] = useState(false);
  const { offer, you, act } = props;
  return (
    <div className="actions">
      {props.children}
      {offer !== undefined && (
        <Btn
          kind={offer === 1 - you ? "main" : "plain"}
          disabled={offer === you}
          onClick={() => void act({ type: "draw" })}
        >
          {offer === 1 - you
            ? "무승부 받아들이기"
            : offer === you
              ? "무승부 제안함"
              : "무승부 제안"}
        </Btn>
      )}
      <Btn kind="plain" onClick={() => setAsking(true)}>
        기권
      </Btn>
      {asking && (
        <Modal title="기권할까요?" onClose={() => setAsking(false)}>
          <p>이 판은 상대가 이긴 것으로 끝납니다.</p>
          <div className="row">
            <Btn
              kind="danger"
              onClick={() => {
                setAsking(false);
                void act({ type: "resign" });
              }}
            >
              기권하기
            </Btn>
            <Btn kind="plain" onClick={() => setAsking(false)}>
              계속 두기
            </Btn>
          </div>
        </Modal>
      )}
    </div>
  );
}
