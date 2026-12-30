/**
 * @neo/game-client — Neo.net 서버의 TS 게임 · 앱 클라이언트 (Cocos Creator · 웹 게임 · Node 봇).
 * C# Neo.Client 와 같은 개념 · 이름: NeoClient · ApiResult · ApiError · auth 세션(자동 갱신 · 게스트 · ID 토큰).
 * React 에 의존하지 않는다. 실시간은 "@neo/game-client/realtime" (@microsoft/signalr 필요).
 */
export {
  AccountRoutes,
  type ApplySanctionRequest,
  type ExternalProviderDto,
  type ExternalTokenProvider,
  ExternalTokenProviders,
  type RegisterRequest,
  type SanctionDto,
  SanctionRoutes,
  type TokenResponse,
  type UserDto,
} from "./account";

export { NeoAuthSession, newLoginState, type SessionEndReason } from "./auth";
export {
  ClientVersionHeader,
  IdempotencyKeyHeader,
  NeoClient,
  type NeoClientOptions,
  type RequestOptions,
  retryAfterMs,
} from "./client";
export {
  CloudSave,
  type CloudSaveOpened,
  type CloudSaveOptions,
  type CloudSaveState,
} from "./cloud-save";
export {
  type AssetChange,
  type AssetKind,
  AssetKinds,
  type BalanceDto,
  type BalanceShortfall,
  EconomyRoutes,
  type LedgerEntryDto,
  type LedgerOperationRequest,
  type LedgerPageDto,
  type LedgerReceiptDto,
  NeoEconomy,
  type WalletDto,
} from "./economy";
export {
  ApiError,
  ApiErrorCodes,
  type ApiErrorDetails,
  ApiException,
  type ApiFailure,
  ApiResult,
  type ApiSuccess,
  isApiException,
  NeoETag,
  type ProblemDetails,
} from "./errors";
export { createNeoMutator } from "./orval";
export { NeoPresence, type OnlineCountDto, type OnlineUsersPage, PresenceRoutes } from "./presence";
export { type ApiPage, NeoQuery } from "./query";
export {
  createDeviceCredential,
  type DeviceCredential,
  type DeviceCredentialStore,
  MemoryDeviceCredentialStore,
  MemoryTokenStore,
  type RandomBytes,
  StorageDeviceCredentialStore,
  type StorageLike,
  StorageTokenStore,
  type StoredTokens,
  type TokenStore,
} from "./stores";
export {
  fetchTransport,
  type NeoTransport,
  type TransportRequest,
  type TransportResponse,
  TransportTimeoutError,
  xhrTransport,
} from "./transport";
export { createWebLogin, type LoginStateStorage, type WebLoginOptions } from "./web-login";
