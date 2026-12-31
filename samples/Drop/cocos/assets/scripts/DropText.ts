/** 화면의 글. 코드에는 키만 두고 글은 모두 여기에 둔다. {0} 자리는 코드가 차례대로 채운다. */
const ko = {
  "app.name": "Neo Drop",
  "drop.logging_in": "로그인 중…",
  "drop.login_failed": "로그인 실패: {0}",
  "drop.kicked": "다른 곳에서 같은 계정으로 접속해 연결이 끊겼습니다.",
  "drop.ready": "Enter: 새 판",
  "drop.starting": "새 판 받는 중…",
  "drop.start_too_often": "너무 자주 시작했습니다. 잠시 뒤에.",
  "drop.start_failed": "시작 실패: {0}",
  "drop.bot_playing": "자동 플레이 (조각 {0}개)",
  "drop.nothing_placed": "놓은 조각이 없습니다. Enter: 새 판",
  "drop.submitting": "점수 제출 중…",
  "drop.submit_too_often": "제출이 너무 잦습니다.",
  "drop.submit_failed": "제출 실패: {0} ({1})",
  "drop.new_best": "최고 기록! ",
  "drop.result": "{0}점수 {1} · +{2} coin · 전체 {3}위 · 오늘 {4}위\nEnter: 새 판",
  "board.failed": "순위표를 읽지 못했습니다 ({0})",
  "board.all": "전체",
  "board.daily": "오늘",
  "board.empty": "아직 기록이 없습니다",
  "board.my_rank": "{0}위 · {1}",
  "board.text": "{0} 순위 (Tab 전환)\n\n{1}\n\n내 순위: {2}",
  "hud.score": "점수  {0}",
  "hud.lines": "줄    {0}",
  "hud.level": "단계  {0}",
  "hud.best": "최고  {0}",
  "hud.coin": "coin  {0}",
  "hud.online": "접속  {0}명",
};

export function t(key: keyof typeof ko, ...args: (string | number)[]): string {
  return ko[key].replace(/\{(\d+)\}/g, (_, i) => String(args[Number(i)]));
}
