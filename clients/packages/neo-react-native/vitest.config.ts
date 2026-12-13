import { fileURLToPath } from "node:url";
import { defineConfig } from "vitest/config";

// React Native 와 Expo 네이티브 모듈은 Node 에서 돌지 않으므로 테스트에서는 작은 대역(test/)으로 바꾼다.
const stub = (name: string) => fileURLToPath(new URL(`./test/${name}.ts`, import.meta.url));

export default defineConfig({
  test: {
    environment: "jsdom",
    alias: {
      "react-native": stub("react-native"),
      "expo-secure-store": stub("expo-secure-store"),
      "expo-constants": stub("expo-constants"),
      "expo-linking": stub("expo-linking"),
      "expo-web-browser": stub("expo-web-browser"),
    },
  },
});
