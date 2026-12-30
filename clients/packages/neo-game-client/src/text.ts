/** 클라이언트가 만드는 오류 문구 (서버 문구는 서버가 번역한다). 언어를 정하지 않았으면 서버 기본(ko) 과 같게 한국어. */
const isKorean = (language: string | undefined) =>
  !language || language.toLowerCase().startsWith("ko");

export const clientText = {
  networkError: (language?: string) =>
    isKorean(language)
      ? "서버에 연결할 수 없습니다. 네트워크를 확인해 주세요."
      : "Cannot reach the server. Please check your network.",
  timeout: (language?: string) =>
    isKorean(language)
      ? "서버 응답이 늦습니다. 잠시 후 다시 시도해 주세요."
      : "The server took too long to respond. Please try again.",
  invalidResponse: (language?: string) =>
    isKorean(language) ? "서버 응답을 해석하지 못했습니다." : "Could not read the server response.",
  notSignedIn: (language?: string) =>
    isKorean(language) ? "로그인이 필요합니다." : "Please sign in.",
  loginExpired: (language?: string) =>
    isKorean(language)
      ? "로그인을 확인하지 못했습니다. 처음부터 다시 해 주세요."
      : "Could not verify the sign-in. Please start again.",
  failure: (language: string | undefined, status: number) =>
    isKorean(language)
      ? `요청을 처리하지 못했습니다 (${status}).`
      : `The request failed (${status}).`,
};
