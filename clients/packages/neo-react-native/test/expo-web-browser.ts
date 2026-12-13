export const calls: { url: string; redirect: string }[] = [];
export const next: { result: { type: string; url?: string } } = { result: { type: "cancel" } };
export async function openAuthSessionAsync(url: string, redirect: string) {
  calls.push({ url, redirect });
  return next.result;
}
