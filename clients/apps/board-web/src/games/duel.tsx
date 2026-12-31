import { type ReactNode, useState } from "react";
import { t } from "../text";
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
          <b>{i === props.you ? t("common.me") : p.name}</b>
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
            ? t("duel.accept_draw")
            : offer === you
              ? t("duel.draw_offered_mark")
              : t("duel.offer_draw")}
        </Btn>
      )}
      <Btn kind="plain" onClick={() => setAsking(true)}>
        {t("duel.resign")}
      </Btn>
      {asking && (
        <Modal title={t("duel.resign_title")} onClose={() => setAsking(false)}>
          <p>{t("duel.resign_body")}</p>
          <div className="row">
            <Btn
              kind="danger"
              onClick={() => {
                setAsking(false);
                void act({ type: "resign" });
              }}
            >
              {t("duel.resign_yes")}
            </Btn>
            <Btn kind="plain" onClick={() => setAsking(false)}>
              {t("duel.resign_no")}
            </Btn>
          </div>
        </Modal>
      )}
    </div>
  );
}
