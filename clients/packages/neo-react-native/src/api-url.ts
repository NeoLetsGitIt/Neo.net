import Constants from "expo-constants";

/**
 * 개발 중 서버 주소. 실기기·에뮬레이터에서는 localhost 가 PC 가 아니므로,
 * 개발 서버(Metro)가 떠 있는 PC 의 주소를 hostUri 에서 꺼내 그 PC 의 port 로 보낸다.
 *
 * 운영 주소는 빌드 때 EXPO_PUBLIC_API_URL 로 넣는다. Expo 는 앱 코드에 그대로 적힌
 * process.env.EXPO_PUBLIC_* 만 값으로 바꾸므로, 그 부분은 앱에 둔다:
 * <code>const apiUrl = process.env.EXPO_PUBLIC_API_URL || devServerApiUrl(5190);</code>
 */
export function devServerApiUrl(port: number): string {
  const host = Constants.expoConfig?.hostUri?.split(":")[0];
  return `http://${host ?? "localhost"}:${port}`;
}
