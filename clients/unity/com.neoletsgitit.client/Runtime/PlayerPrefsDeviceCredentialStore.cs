// 엔진에서 미검증: Unity 에디터·빌드에서 아직 돌려 보지 않은 코드다.
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Neo.Client.Unity
{
    /// <summary>
    /// 게스트 로그인의 기기 자격 증명(기기 ID · 비밀값)을 PlayerPrefs 에 저장한다. 토큰과 다른 키 — 로그아웃해도 남는다.
    /// <para>
    /// 보안 한계: PlayerPrefs 는 암호화되지 않는다. 비밀값을 읽으면 그 게스트 계정에 들어올 수 있으므로,
    /// 출시 빌드에서는 iOS Keychain · Android Keystore 를 쓰는 IDeviceCredentialStore 를 권한다.
    /// 앱을 지우면(또는 WebGL 브라우저 저장소를 지우면) 게스트 계정을 잃는다 — 진행이 쌓이면 승격(UpgradeGuestAsync · LinkIdTokenAsync)을 권한다.
    /// </para>
    /// </summary>
    public sealed class PlayerPrefsDeviceCredentialStore : IDeviceCredentialStore
    {
        private readonly string _key;
        private readonly IMainThreadDispatcher _dispatcher;

        public PlayerPrefsDeviceCredentialStore(string key = "neo.client.device", IMainThreadDispatcher dispatcher = null)
        {
            _key = key;
            _dispatcher = dispatcher ?? UnityMainThreadDispatcher.Instance;
        }

        public Task<DeviceCredential> LoadAsync(CancellationToken cancellationToken = default)
            => OnMainThread(() => DeviceCredential.FromJson(PlayerPrefs.GetString(_key, null)));

        public Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken = default)
            => OnMainThread(() =>
            {
                PlayerPrefs.SetString(_key, credential.ToJson());
                PlayerPrefs.Save();
                return true;
            });

        public Task ClearAsync(CancellationToken cancellationToken = default)
            => OnMainThread(() =>
            {
                PlayerPrefs.DeleteKey(_key);
                PlayerPrefs.Save();
                return true;
            });

        private Task<T> OnMainThread<T>(System.Func<T> work)
        {
            var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _dispatcher.Post(() =>
            {
                try
                {
                    source.SetResult(work());
                }
                catch (System.Exception ex)
                {
                    source.SetException(ex);
                }
            });
            return source.Task;
        }
    }
}
