export interface Car {
  at: number;
  length: number;
  across: boolean;
  /** 뒤로 · 앞으로 밀 수 있는 칸 수. */
  back: number;
  ahead: number;
}

/** 판의 글자에서 차들을 읽는다. 순서가 곧 서버의 차 번호다. */
export function readCars(board: string): Car[] {
  const cars: Car[] = [];
  for (let c = 0; ; c++) {
    const letter = String.fromCharCode(65 + c);
    const at = board.indexOf(letter);
    if (at < 0) return cars;
    const across = at % 6 < 5 && board[at + 1] === letter;
    const step = across ? 1 : 6;
    const length = board.split(letter).length - 1;
    const lane = across ? at % 6 : Math.floor(at / 6);
    let back = 0;
    while (back < lane && board[at - (back + 1) * step] === ".") back++;
    let ahead = 0;
    while (lane + length + ahead < 6 && board[at + (length + ahead) * step] === ".") ahead++;
    cars.push({ at, length, across, back, ahead });
  }
}
