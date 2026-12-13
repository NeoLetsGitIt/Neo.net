// Expo 는 npm 워크스페이스(clients/)를 자동으로 인식한다.
// 화면 문구 카탈로그는 clients/ 밖(.NET 프로젝트)에 있으므로 그 폴더만 추가로 지켜본다.
const path = require("node:path");
const { getDefaultConfig } = require("expo/metro-config");

const config = getDefaultConfig(__dirname);
const catalogs = path.resolve(
  __dirname,
  "../../../src/Services/WideWorldImporters/Neo.WideWorldImporters.App/Localization",
);
config.watchFolders = [...(config.watchFolders ?? []), catalogs];

module.exports = config;
