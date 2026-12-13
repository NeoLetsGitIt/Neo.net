// 엔진 검증: Unity 6 (6000.0.64f1) WebGL(IL2CPP, 코드 제거 High) 빌드에서 UnityLinker 입력에 들어가는 것을 확인했다.
using System.IO;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.UnityLinker;

namespace Neo.Client.Unity.Editor
{
    /// <summary>
    /// 패키지의 Runtime/link.xml 을 UnityLinker 에 넘긴다.
    /// Unity 는 Assets 아래의 link.xml 만 스스로 찾고 패키지(Packages/…) 안의 것은 읽지 않으므로, 이것이 없으면 IL2CPP 코드 제거에서 보호가 걸리지 않는다.
    /// </summary>
    internal sealed class NeoLinkXmlProcessor : IUnityLinkerProcessor
    {
        private const string PackageName = "com.neoletsgitit.client";

        public int callbackOrder => 0;

        public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/" + PackageName);
            var root = package != null ? package.resolvedPath : Path.GetFullPath("Packages/" + PackageName);
            return Path.Combine(root, "Runtime", "link.xml");
        }
    }
}
