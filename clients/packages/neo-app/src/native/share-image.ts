import { Directory, Filesystem } from "@capacitor/filesystem";
import { Share } from "@capacitor/share";
import { isApp } from "./server";

const asFile = (image: Blob, name: string) => new File([image], name, { type: image.type });

/** 공유 창을 띄울 수 있는가. 웹은 보안 주소이고 브라우저가 파일 공유를 지원할 때만. */
export const canShareImage = (image: Blob, name: string) =>
  isApp || !!navigator.canShare?.({ files: [asFile(image, name)] });

/** 폰의 공유 창으로 보낸다 (메신저, 사진첩에 저장 등). 사용자가 닫은 것은 오류가 아니다. */
export async function shareImage(image: Blob, name: string) {
  try {
    if (!isApp) return await navigator.share({ files: [asFile(image, name)] });
    const data = await new Promise<string>((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve(String(reader.result).split(",")[1] ?? "");
      reader.onerror = () => reject(reader.error);
      reader.readAsDataURL(image);
    });
    const { uri } = await Filesystem.writeFile({ path: name, data, directory: Directory.Cache });
    await Share.share({ files: [uri] });
  } catch (error) {
    if (error instanceof Error && /abort|cancel/i.test(`${error.name} ${error.message}`)) return;
    throw error;
  }
}
