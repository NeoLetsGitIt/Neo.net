// Cocos Creator "cc" 모듈 중 어댑터 · 예시가 쓰는 부분만 적은 형식 스텁 — 엔진 없이 tsc 로 검사하려는 것.
// 실제 프로젝트에서는 엔진이 주는 형식(temp/declarations)을 쓰고 이 파일은 복사하지 않는다.
declare module "cc" {
  export namespace sys {
    const localStorage: {
      getItem(key: string): string | null;
      setItem(key: string, value: string): void;
      removeItem(key: string): void;
    };
    const isNative: boolean;
    const isBrowser: boolean;
    const os: string;
    const osVersion: string;
    const platform: string | number;
    const languageCode: string;
  }

  export class Component {
    node: unknown;
  }

  export class EditBox extends Component {
    string: string;
  }

  export class Label extends Component {
    string: string;
  }

  export namespace _decorator {
    function ccclass(name?: string): ClassDecorator;
    function property(target: object, propertyKey: string | symbol): void;
    function property(type: unknown): PropertyDecorator;
  }
}
