// 서버(samples/Board/Neo.Board.Server/BoardContracts.cs)와 같은 모양
export interface GameInfo {
  id: string;
  name: string;
  summary: string;
  minPlayers: number;
  maxPlayers: number;
  realTime: boolean;
}

export type RoomMode = "public" | "password" | "invite";
export type RoomStatus = "waiting" | "playing" | "finished";

export interface RoomSummary {
  id: string;
  game: string;
  gameName: string;
  title: string;
  mode: RoomMode;
  status: RoomStatus;
  host: string;
  count: number;
  capacity: number;
  invited: boolean;
  canJoin: boolean;
  reason: string | null;
}

export interface RoomPlayer {
  userId: string;
  name: string;
  connected: boolean;
  away: boolean;
  left: boolean;
}

export interface GameResult {
  scores: number[];
  winners: number[];
}

export interface Play {
  waiting: number[];
  deadline: number | null;
  now: number;
  log: string[];
  result: GameResult | null;
  view: unknown;
}

export interface Room {
  id: string;
  seq: number;
  game: GameInfo;
  title: string;
  mode: RoomMode;
  status: RoomStatus;
  capacity: number;
  hostId: string;
  you: number;
  players: RoomPlayer[];
  invited: string[];
  play: Play | null;
}

export interface Invite {
  id: string;
  title: string;
  gameName: string;
  from: string;
}

/** 게임 화면이 받는 것. V = 그 게임의 view 모양. */
export interface GameProps<V> {
  view: V;
  you: number;
  players: RoomPlayer[];
  /** 지금 행동을 기다리는 자리들. */
  waiting: number[];
  over: boolean;
  act: (action: Record<string, unknown>) => Promise<boolean>;
}
