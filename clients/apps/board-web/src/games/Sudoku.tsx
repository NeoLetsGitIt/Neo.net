import { useCallback, useEffect, useState } from "react";
import { sound } from "../sound";
import { t } from "../text";
import type { GameProps } from "../types";
import { Avatar, Btn } from "../ui";
import { Elapsed, LevelPick, levels, useClock } from "./race";

interface View {
  level: number;
  leader: number;
  puzzle: string;
  cells: number[];
  wrong: number[];
  notes: number[];
  filled: number[];
  blanks: number;
  mistakes: number[];
  hints: number;
  lockedUntil: number;
  startedAt: number;
  answer: string | null;
  ending: string | null;
}

const about = [t("sudoku.level_easy"), t("sudoku.level_normal"), t("sudoku.level_hard")];
const digits = [1, 2, 3, 4, 5, 6, 7, 8, 9];
const box = (at: number) => Math.floor(at / 27) * 3 + Math.floor((at % 9) / 3);
const related = (a: number, b: number) =>
  Math.floor(a / 9) === Math.floor(b / 9) || a % 9 === b % 9 || box(a) === box(b);

export function Sudoku({ view, you, players, act, over }: GameProps<View>) {
  const [cell, setCell] = useState<number | null>(null);
  const [memo, setMemo] = useState(false);
  const playing = view.level >= 0 && !over;
  const now = useClock(playing);
  const solo = players.length === 1;
  const mistakes = view.mistakes[you] ?? 0;
  useEffect(() => {
    if (mistakes) sound("bad");
  }, [mistakes]);

  /** 바꿀 수 있는 칸: 비었거나 틀린 칸. */
  const open = (at: number) => view.cells[at] === 0 || view.wrong.includes(at);
  const locked = Math.max(0, Math.ceil((view.lockedUntil - now) / 1000));
  const write = useCallback(
    (value: number, note: boolean) => {
      if (cell !== null) void act({ type: note ? "note" : "place", cell, value });
    },
    [cell, act],
  );
  useEffect(() => {
    if (!playing) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      const step = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -9, ArrowDown: 9 }[e.key];
      if (step) {
        e.preventDefault();
        setCell((c) => (c === null ? 40 : (c + step + 81) % 81));
      } else if (/^[1-9]$/.test(e.key)) write(Number(e.key), memo);
      else if (e.key === "Backspace" || e.key === "Delete") {
        if (cell !== null) void act({ type: "clear", cell });
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [playing, write, memo, cell, act]);

  if (view.level < 0) {
    return (
      <div className="game sudoku">
        <LevelPick leader={view.leader} you={you} players={players} about={about} act={act} />
      </div>
    );
  }

  const picked = cell === null ? 0 : (view.cells[cell] ?? 0);
  const can = playing && cell !== null && open(cell);
  const left = (n: number) =>
    9 - view.cells.filter((v, at) => v === n && !view.wrong.includes(at)).length;

  return (
    <div className="game sudoku">
      <div className="status-line">
        <span className="plain-chip">{levels[view.level]}</span>
        {!over && <Elapsed now={now} from={view.startedAt} />}
        {players.map((p, i) => (
          <span key={p.userId}>
            <Avatar seat={i} mood={over && view.filled[i] === view.blanks ? "happy" : "idle"} />
            <b>
              {view.filled[i]}/{view.blanks}
            </b>
            {t("sudoku.wrong_tag", view.mistakes[i])}
          </span>
        ))}
        {solo && view.hints > 0 && (
          <span className="plain-chip">{t("sudoku.hint_count", view.hints)}</span>
        )}
      </div>
      <div className="sudoku-grid">
        {view.cells.map((value, at) => {
          const given = view.puzzle[at] !== "0";
          const wrong = view.wrong.includes(at);
          const answer = over && open(at) ? view.answer?.[at] : null;
          const kind = [
            given && "given",
            wrong && !answer && "wrong",
            answer && "answer",
            cell === at
              ? "picked"
              : picked > 0 && picked === value
                ? "same"
                : cell !== null && related(cell, at) && "near",
            at % 9 === 2 || at % 9 === 5 ? "right" : "",
            Math.floor(at / 9) === 2 || Math.floor(at / 9) === 5 ? "bottom" : "",
          ];
          const notes = view.notes[at] ?? 0;
          return (
            <button
              type="button"
              key={at}
              className={kind.filter(Boolean).join(" ")}
              onClick={() => setCell(at)}
              aria-label={t(
                "sudoku.cell_label",
                Math.floor(at / 9) + 1,
                (at % 9) + 1,
                value || t("sudoku.blank"),
                wrong ? t("sudoku.wrong_mark") : "",
              )}
            >
              {answer ??
                (value > 0 ? (
                  value
                ) : notes > 0 ? (
                  <span className="notes">
                    {digits.map((n) => (
                      <i key={n}>{(notes >> n) & 1 ? n : ""}</i>
                    ))}
                  </span>
                ) : (
                  ""
                ))}
            </button>
          );
        })}
      </div>
      <p className={`hint ${locked ? "alert" : ""}`}>
        {over
          ? (view.ending ?? "")
          : locked
            ? t("sudoku.hint_resting", locked)
            : cell === null
              ? t("sudoku.hint_choose_cell")
              : memo
                ? t("sudoku.hint_memo")
                : t("sudoku.hint_choose_digit")}
      </p>
      {!over && (
        <>
          <div className="sudoku-keys">
            {digits.map((n) => (
              <button
                type="button"
                key={n}
                disabled={!can || left(n) === 0 || (!memo && locked > 0)}
                onClick={() => write(n, memo)}
                aria-label={t("sudoku.write", n)}
              >
                {n}
                <small>{left(n)}</small>
              </button>
            ))}
          </div>
          <div className="actions">
            <Btn kind={memo ? "main" : "plain"} onClick={() => setMemo(!memo)}>
              {t("sudoku.memo", memo ? t("sudoku.on") : t("sudoku.off"))}
            </Btn>
            <Btn
              kind="plain"
              disabled={!can}
              onClick={() => cell !== null && void act({ type: "clear", cell })}
            >
              {t("sudoku.erase")}
            </Btn>
            {solo && (
              <Btn
                kind="plain"
                disabled={!can}
                onClick={() => cell !== null && void act({ type: "hint", cell })}
              >
                {t("sudoku.hint")}
              </Btn>
            )}
          </div>
        </>
      )}
    </div>
  );
}
