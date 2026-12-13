import { type ApiError, isApiError, isVersionMismatch } from "@neo/client";
import { useCallback, useMemo, useState } from "react";
import { useNeoText } from "./i18n";

/**
 * 서버 오류를 화면 상태로 들고 있는 값 — Blazor 의 NeoComponentBase.ErrorMessage + NeoServerValidator 에 해당한다.
 *
 * - 검증 오류(ProblemDetails.errors)는 필드별로 `field("heroName")` 에서 꺼내 입력 아래에 보여 준다.
 * - 필드 오류가 없는 실패(중복 이름, 비밀번호 틀림 …)는 `message` 한 줄로 보여 준다.
 * - 서버에 닿지 못한 실패(네트워크)는 `neo.ui.request_failed` 문구(또는 fallback)로 바꾼다.
 * - 동시성 충돌(412, If-Match 가 낡음)은 `onVersionMismatch` 를 주면 그것을 부르고(최신 값 다시 받기) `neo.ui.version_reloaded` 문구를 보인다.
 */
export interface ServerErrors {
  /** 폼 위에 한 줄로 보여 줄 오류. 필드 오류만 있으면 undefined. */
  readonly message: string | undefined;
  /** 필드 이름(camelCase, TS 모델과 같은 이름) → 첫 번째 오류 문구. */
  readonly fields: Readonly<Record<string, string>>;
  /** 마지막으로 받은 오류 원본 (ApiError 면 code·status 로 분기할 수 있다). */
  readonly error: unknown;
  /** 오류가 하나라도 있는가. */
  readonly hasErrors: boolean;
  /** 필드의 오류 문구. */
  field(name: string): string | undefined;
  /** 오류를 받아 상태로 만든다. mutation 의 onError 에 그대로 넘긴다. */
  capture(error: unknown): void;
  /** 서버 응답이 아닌 실패(소셜 로그인 취소 등)를 한 줄 문구로 보여 준다. */
  show(message: string): void;
  /** 모든 오류를 지운다. 다시 제출할 때 부른다. */
  clear(): void;
  /** 한 필드의 오류만 지운다. 사용자가 그 필드를 고치면 부른다 (NeoServerValidator 와 같은 동작). */
  clearField(name: string): void;
  /** `useCreateX({ mutation: { ...errors.handlers, onSuccess } })` — 시작할 때 지우고 실패하면 담는다. */
  readonly handlers: { onMutate: () => void; onError: (error: unknown) => void };
}

export interface ServerErrorsOptions {
  /** 서버에 닿지 못했을 때(ApiError 가 아닐 때) 보여 줄 문구. 기본은 neo.ui.request_failed. */
  fallback?: string;
  /**
   * 특정 오류를 화면 흐름으로 처리하고 오류로 보여 주지 않을 때 true 를 돌려준다.
   * 예: `e => e.code === "account.two_factor_required" && (setStep("two-factor"), true)`
   */
  intercept?: (error: ApiError) => boolean;
  /**
   * 동시성 충돌(412 version_mismatch — 다른 곳에서 먼저 바뀜)일 때 부른다: 최신 값을 다시 받는다.
   * 주면 오류 문구는 `versionMismatchMessage` (기본 neo.ui.version_reloaded "최신 내용을 불러왔으니 다시 시도"),
   * 안 주면 서버 문구(neo.error.version_mismatch "다시 불러온 뒤 시도")를 그대로 보인다.
   * 예: `useServerErrors({ onVersionMismatch: () => item.refetch() })` — 화면마다 intercept 로 412 를 처리하던 코드를 대신한다.
   */
  onVersionMismatch?: (error: ApiError) => void;
  /** onVersionMismatch 를 불렀을 때 보일 문구. */
  versionMismatchMessage?: string;
}

interface State {
  message: string | undefined;
  fields: Record<string, string>;
  error: unknown;
}

const empty: State = { message: undefined, fields: {}, error: undefined };

export function useServerErrors(options: ServerErrorsOptions = {}): ServerErrors {
  const t = useNeoText();
  const [state, setState] = useState<State>(empty);
  const { fallback, intercept, onVersionMismatch, versionMismatchMessage } = options;

  const capture = useCallback(
    (error: unknown) => {
      if (isApiError(error)) {
        if (intercept?.(error)) {
          setState(empty);
          return;
        }
        if (onVersionMismatch && isVersionMismatch(error)) {
          onVersionMismatch(error);
          setState({
            message: versionMismatchMessage ?? t("neo.ui.version_reloaded"),
            fields: {},
            error,
          });
          return;
        }
        const fields = error.fieldErrors();
        setState({
          message: Object.keys(fields).length > 0 ? undefined : error.message,
          fields,
          error,
        });
        return;
      }
      setState({ message: fallback ?? t("neo.ui.request_failed"), fields: {}, error });
    },
    [fallback, intercept, onVersionMismatch, versionMismatchMessage, t],
  );

  const clear = useCallback(() => setState(empty), []);
  const show = useCallback(
    (message: string) => setState({ message, fields: {}, error: undefined }),
    [],
  );

  const clearField = useCallback(
    (name: string) =>
      setState((s) => {
        if (!(name in s.fields)) return s;
        const { [name]: _removed, ...rest } = s.fields;
        return { ...s, fields: rest };
      }),
    [],
  );

  return useMemo<ServerErrors>(
    () => ({
      message: state.message,
      fields: state.fields,
      error: state.error,
      hasErrors: state.message !== undefined || Object.keys(state.fields).length > 0,
      field: (name) => state.fields[name],
      capture,
      show,
      clear,
      clearField,
      handlers: { onMutate: clear, onError: capture },
    }),
    [state, capture, show, clear, clearField],
  );
}
