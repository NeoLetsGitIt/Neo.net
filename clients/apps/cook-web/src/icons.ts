/** 네온 레인 입체 아이콘: 이름("wheat2", "coin") → 이미지 주소. 파일은 scripts/icons.mjs 가 만든다. */
const byName = (files: Record<string, string>) =>
  Object.fromEntries(
    Object.entries(files).map(([path, url]) => [path.replace(/^.*\/|\.webp$/g, ""), url]),
  );

export const icons = byName(
  import.meta.glob<string>("./icons/*.webp", { eager: true, query: "?url", import: "default" }),
);
/** 같은 아이콘이 움직이는 것. 한 개가 80KB 쯤이라 크게 보이는 곳에서만 쓴다. */
export const movingIcons = byName(
  import.meta.glob<string>("./icons/moving/*.webp", {
    eager: true,
    query: "?url",
    import: "default",
  }),
);
