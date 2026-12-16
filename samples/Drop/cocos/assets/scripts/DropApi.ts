/**
 * Neo Drop 서버 API 계약 — 서버 samples/Drop/Neo.Drop.Server/DropContracts.cs 와 같은 이름 · 경로 (손으로 옮겼다).
 */
export const DropRoutes = {
  games: "api/drop/games",
  result: (gameId: string) => `api/drop/games/${encodeURIComponent(gameId)}/result`,
  leaderboard: "api/drop/leaderboard",
  hub: "/hubs/drop",
  leaderboardChangedEvent: "drop.leaderboard",
  coin: "coin",
} as const;

export const DropErrors = {
  gameNotFound: "drop.game_not_found",
  alreadySubmitted: "drop.already_submitted",
  invalidActions: "drop.invalid_actions",
  scoreMismatch: "drop.score_mismatch",
  tooFast: "drop.too_fast",
} as const;

export interface DropGameDto {
  gameId: string;
  seed: number;
  width: number;
  height: number;
  rulesVersion: number;
}

export interface DropResultRequest {
  actions: string;
  score: number;
  lines: number;
}

export interface DropResultDto {
  gameId: string;
  score: number;
  lines: number;
  pieces: number;
  reward: number;
  coins: number;
  best: number;
  newBest: boolean;
  rank: number;
  dailyRank: number;
}

export interface LeaderboardEntryDto {
  rank: number;
  userId: string;
  name: string;
  score: number;
}

export type LeaderboardPeriod = "all" | "daily";

export interface LeaderboardDto {
  period: LeaderboardPeriod;
  entries: LeaderboardEntryDto[];
  me?: LeaderboardEntryDto | null;
}

export interface LeaderboardChangedDto {
  userId: string;
  name: string;
  score: number;
}
