import { type ApiError, neoFetch } from "@neo/client";

/** orval 이 만든 함수가 쓰는 요청 함수. 설정(주소, 쿠키/JWT, 언어)은 앱에서 configureNeoClient 로 한다. */
export const wideWorldImportersFetch = <T>(url: string, init?: RequestInit): Promise<T> =>
  neoFetch<T>(url, init);

/** 생성된 훅의 오류 타입: 상태 코드와 상관없이 항상 ApiError (ProblemDetails 를 담음). */
export type ErrorType<_Error> = ApiError;

export default wideWorldImportersFetch;
