/** AdventureWorks 가격은 미국 달러다 — 화면 언어와 상관없이 $ 로 보인다. */
const usd = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });

export const formatUsd = (value: number) => usd.format(value);
