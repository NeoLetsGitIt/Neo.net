using Foundation;

namespace Neo.WideWorldImporters.Maui;

/// <summary>
/// UIKit 장면(scene) 수명 주기. iOS · Mac Catalyst 27 SDK 부터는 Info.plist 의 UIApplicationSceneManifest 와 장면 델리게이트가
/// 있어야 한다 (없으면 빌드 MT7199, OS 27 에서 실행하면 바로 종료). 창 만들기는 MAUI 가 그대로 한다 — 창은 하나.
/// </summary>
[Register("SceneDelegate")]
public class SceneDelegate : MauiUISceneDelegate
{
}
