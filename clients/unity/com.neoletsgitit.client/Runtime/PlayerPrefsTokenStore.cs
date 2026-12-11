// 엔진에서 미검증: Unity 에디터·빌드에서 아직 돌려 보지 않은 코드다.
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Neo.Client.Unity
{
    /// <summary>
    /// 토큰을 PlayerPrefs 에 JSON 으로 저장한다 (앱을 다시 켜도 로그인 유지).
    /// <para>
    /// 보안 한계: PlayerPrefs 는 암호화되지 않는다 — Windows 레지스트리, macOS plist, Android SharedPreferences, WebGL IndexedDB 에 평문으로 남는다.
    /// 루팅·탈옥 기기나 PC 에서는 리프레시 토큰(최대 RefreshTokenDays 동안 유효)을 읽어 갈 수 있다.
    /// 출시 빌드에서는 iOS Keychain · Android Keystore(EncryptedSharedPreferences) 를 쓰는 ITokenStore 로 바꾸는 것을 권한다.
    /// 서버는 회전된 토큰의 재사용을 감지해 같은 로그인의 토큰을 모두 폐기하므로, 복사된 토큰은 한쪽이 쓰는 순간 둘 다 끊긴다.
    /// </para>
    /// PlayerPrefs 는 메인 스레드에서만 부를 수 있다 — NeoAuthSession 은 로그인·갱신 직후 저장하므로 Dispatcher 로 메인 스레드에 넘긴다.
    /// </summary>
    public sealed class PlayerPrefsTokenStore : ITokenStore
    {
        private readonly string _key;
        private readonly IMainThreadDispatcher _dispatcher;

        public PlayerPrefsTokenStore(string key = "neo.client.tokens", IMainThreadDispatcher dispatcher = null)
        {
            _key = key;
            _dispatcher = dispatcher ?? UnityMainThreadDispatcher.Instance;
        }

        public Task<StoredTokens> LoadAsync(CancellationToken cancellationToken = default)
            => OnMainThread(() => StoredTokens.FromJson(PlayerPrefs.GetString(_key, null)));

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
            => OnMainThread(() =>
            {
                PlayerPrefs.SetString(_key, tokens.ToJson());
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
