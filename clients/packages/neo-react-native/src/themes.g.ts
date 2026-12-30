// 자동 생성 — 직접 고치지 않는다 (ThemeTests, 원본은 Neo.Core/Theming/Themes).

export interface NeoTheme {
  name: string;
  label: string;
  dark: boolean;
  radius: number;
  buttonRadius: number;
  colors: {
    background: string;
    surface: string;
    surfaceSunken: string;
    text: string;
    muted: string;
    border: string;
    primary: string;
    primaryHover: string;
    onPrimary: string;
    accent: string;
    onAccent: string;
    success: string;
    warning: string;
    danger: string;
    onDanger: string;
  };
}

export const defaultTheme = "gallery";

export const themes: readonly NeoTheme[] = [
  {
    name: "day",
    label: "기본 낮",
    dark: false,
    radius: 14,
    buttonRadius: 14,
    colors: {
      background: "#e4f5f1",
      surface: "#ffffff",
      surfaceSunken: "#cde8e2",
      text: "#12312f",
      muted: "#40605c",
      border: "#5f827d",
      primary: "#00797a",
      primaryHover: "#004f50",
      onPrimary: "#ffffff",
      accent: "#ffc72e",
      onAccent: "#2b2100",
      success: "#1259a6",
      warning: "#a84e00",
      danger: "#b3261e",
      onDanger: "#ffffff",
    },
  },
  {
    name: "gallery",
    label: "갤러리",
    dark: false,
    radius: 0,
    buttonRadius: 0,
    colors: {
      background: "#e0dfdf",
      surface: "#f0efef",
      surfaceSunken: "#cfcece",
      text: "#0d0d0d",
      muted: "#343a38",
      border: "#646a68",
      primary: "#343a38",
      primaryHover: "#0d0d0d",
      onPrimary: "#ffffff",
      accent: "#d6c288",
      onAccent: "#0d0d0d",
      success: "#1c4d70",
      warning: "#85500f",
      danger: "#8f231c",
      onDanger: "#ffffff",
    },
  },
  {
    name: "neon-rain",
    label: "네온 레인",
    dark: true,
    radius: 10,
    buttonRadius: 10,
    colors: {
      background: "#121838",
      surface: "#43201a",
      surfaceSunken: "#0a0c22",
      text: "#fff1d8",
      muted: "#e3c5a3",
      border: "#b98e6e",
      primary: "#ffcf7d",
      primaryHover: "#c4832f",
      onPrimary: "#2b1405",
      accent: "#ff8cc3",
      onAccent: "#33061d",
      success: "#7be8b2",
      warning: "#ffc24a",
      danger: "#ffb3a3",
      onDanger: "#3d0a04",
    },
  },
  {
    name: "night",
    label: "기본 밤",
    dark: true,
    radius: 14,
    buttonRadius: 14,
    colors: {
      background: "#0d2322",
      surface: "#17393a",
      surfaceSunken: "#081817",
      text: "#eaf7f4",
      muted: "#a9c8c3",
      border: "#7fa39e",
      primary: "#43d3c6",
      primaryHover: "#6fe0d5",
      onPrimary: "#06302e",
      accent: "#ffd255",
      onAccent: "#2b2100",
      success: "#8cc4ff",
      warning: "#ffa94d",
      danger: "#ffb0a5",
      onDanger: "#450a05",
    },
  },
  {
    name: "play",
    label: "플레이",
    dark: false,
    radius: 22,
    buttonRadius: 999,
    colors: {
      background: "#ffffff",
      surface: "#eff1f6",
      surfaceSunken: "#dde1eb",
      text: "#111111",
      muted: "#4b4f5b",
      border: "#6c7280",
      primary: "#4352f2",
      primaryHover: "#2530ad",
      onPrimary: "#ffffff",
      accent: "#ffd02e",
      onAccent: "#241c00",
      success: "#00675a",
      warning: "#b34a00",
      danger: "#bf1f1a",
      onDanger: "#ffffff",
    },
  },
  {
    name: "studio",
    label: "스튜디오",
    dark: true,
    radius: 4,
    buttonRadius: 4,
    colors: {
      background: "#121212",
      surface: "#1e1e1e",
      surfaceSunken: "#070707",
      text: "#ffffff",
      muted: "#b4b4b4",
      border: "#858585",
      primary: "#ffffff",
      primaryHover: "#bdbdbd",
      onPrimary: "#121212",
      accent: "#a8d4f5",
      onAccent: "#0b1a26",
      success: "#93ddb4",
      warning: "#f0b070",
      danger: "#ffb0a5",
      onDanger: "#3a0905",
    },
  },
];
