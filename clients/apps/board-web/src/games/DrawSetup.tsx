import { type ReactNode, useState } from "react";
import { t } from "../text";
import type { RoomPlayer } from "../types";
import { Avatar, Btn } from "../ui";

export interface DrawOutcome {
  entry: number;
  name: string;
  text: string;
  hit: boolean;
}

/** 두 뽑기 화면이 함께 받는 것. */
export interface DrawView {
  entries: string[];
  leader: number;
  startedAt: number;
  /** 적을 수 있는 이름의 수, 이름과 상품의 글자 수 (서버의 rules.json). */
  limits: { entries: number; name: number; text: number };
  outcome: DrawOutcome[] | null;
}

/** 다시 뽑을 때 적어 둔 것을 되살린다 (같은 사람들일 때만). */
const drafts = new Map<string, unknown>();

export function useDraft<T>(game: string, players: RoomPlayer[], initial: T) {
  const key = `${game}/${players.map((p) => p.userId).join()}`;
  const [draft, setDraft] = useState<T>(() => (drafts.get(key) as T | undefined) ?? initial);
  const change = (next: T) => {
    drafts.set(key, next);
    setDraft(next);
  };
  return [draft, change] as const;
}

/** 줄마다 고유한 번호 — 가운데 줄을 지워도 입력칸이 섞이지 않게. */
let made = 0;
export interface Line {
  id: number;
  name: string;
  prize: string;
}
export const line = (name: string, prize = ""): Line => ({ id: ++made, name, prize });

/** 이름(과 결과)을 적는 표. */
export function DrawSetup(props: {
  lines: Line[];
  limits: DrawView["limits"];
  onLines: (lines: Line[]) => void;
  prizes?: boolean;
  children?: ReactNode;
  onStart: () => Promise<boolean>;
}) {
  const { lines, onLines, limits } = props;
  const [busy, setBusy] = useState(false);
  const edit = (id: number, change: Partial<Line>) =>
    onLines(lines.map((l) => (l.id === id ? { ...l, ...change } : l)));
  return (
    <form
      className="form draw-setup"
      onSubmit={(e) => {
        e.preventDefault();
        setBusy(true);
        void props.onStart().finally(() => setBusy(false));
      }}
    >
      <ul>
        {lines.map((l, i) => (
          <li key={l.id}>
            <Avatar seat={i} />
            <input
              value={l.name}
              maxLength={limits.name}
              placeholder={t("draw.name")}
              aria-label={t("draw.nth_name", i + 1)}
              onChange={(e) => edit(l.id, { name: e.target.value })}
            />
            {props.prizes && (
              <input
                value={l.prize}
                maxLength={limits.text}
                placeholder={t("draw.pass")}
                aria-label={t("draw.nth_prize", i + 1)}
                onChange={(e) => edit(l.id, { prize: e.target.value })}
              />
            )}
            <Btn
              kind="plain"
              label={t("draw.remove_line", i + 1)}
              disabled={lines.length <= 2}
              onClick={() => onLines(lines.filter((x) => x.id !== l.id))}
            >
              ✕
            </Btn>
          </li>
        ))}
      </ul>
      <Btn
        kind="plain"
        disabled={lines.length >= limits.entries}
        onClick={() => onLines([...lines, line("")])}
      >
        {lines.length >= limits.entries
          ? t("draw.most_entries", limits.entries)
          : t("draw.add_name")}
      </Btn>
      {props.prizes && <p className="hint">{t("draw.prizes_hint")}</p>}
      {props.children}
      <Btn submit disabled={busy || lines.some((l) => !l.name.trim())}>
        {t("draw.start")}
      </Btn>
    </form>
  );
}

/** 준비하는 사람을 기다리는 화면. */
export function DrawWait({ view, players }: { view: DrawView; players: RoomPlayer[] }) {
  return (
    <div className="draw-wait">
      <Avatar seat={view.leader} mood="happy" />
      <p>{t("draw.writing", players[view.leader]?.name)}</p>
    </div>
  );
}

/** 결과 창의 목록. */
export function DrawResult({ outcome }: { outcome: DrawOutcome[] }) {
  return (
    <ol className="ranking draw-result">
      {outcome.map((o) => (
        <li key={o.entry} className={o.hit ? "win" : ""}>
          <Avatar seat={o.entry} mood={o.hit ? "happy" : "idle"} />
          <span>{o.name}</span>
          <b>{o.text}</b>
        </li>
      ))}
    </ol>
  );
}
