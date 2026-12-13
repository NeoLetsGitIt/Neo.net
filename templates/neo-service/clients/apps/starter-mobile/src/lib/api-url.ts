import { devServerApiUrl } from "@neo/react-native";

/**
 * Starter 서버 주소. 빌드 때 EXPO_PUBLIC_API_URL 이 있으면 그것(운영·스테이징, eas env 로 넣는다),
 * 없으면 개발 서버(Metro)가 떠 있는 PC 의 :5299 (실기기·에뮬레이터 공통).
 * Expo 는 앱 코드에 그대로 적힌 process.env.EXPO_PUBLIC_* 만 값으로 바꾸므로 이 줄은 앱에 둔다.
 */
export const apiUrl = process.env.EXPO_PUBLIC_API_URL || devServerApiUrl(5299);
