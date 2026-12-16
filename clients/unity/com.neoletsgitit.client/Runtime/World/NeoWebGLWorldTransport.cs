// 엔진 검증: Unity 6 (6000.0.64f1) WebGL 빌드에서 Neo Wander 샘플 서버로 확인했다 (Chrome — 입장 · 이동 · 서버 간 존 이동 · kick).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Neo.Client.World;

namespace Neo.Client.Unity
{
    /// <summary>
    /// Unity WebGL 용 월드 전송: 브라우저 WebSocket(NeoWorldSocket.jslib)을 <see cref="IWorldTransport"/> 로 감싼다.
    /// WebGL 에는 소켓 · 스레드가 없어 <c>TcpClient</c> · <c>ClientWebSocket</c> 이 동작하지 않는다. 보통은 <see cref="NeoWorldUnity.Options"/> 가 고른다.
    /// </summary>
    /// <remarks>
    /// 존 서버의 WebSocket 주소(<c>Neo:World:Entry:PublicWebSocketUrl</c>)가 있어야 한다. 브라우저 콜백은 메인 스레드에서 오고,
    /// 기다리던 받기 · 연결을 그 자리에서 끝낸다 — SynchronizationContext 를 잠시 비워 SDK 안의 <c>ConfigureAwait(false)</c> 이어짐이
    /// 스레드 풀(WebGL 에는 없다)로 가지 않고 이 자리에서 돌게 한다 (<see cref="NeoWorldUnity.CompleteInline"/>).
    /// </remarks>
    public sealed class NeoWebGLWorldTransport : IWorldTransport
    {
        private static readonly Dictionary<int, NeoWebGLWorldTransport> Transports = new Dictionary<int, NeoWebGLWorldTransport>();
        private static bool _callbacksSet;

        private readonly Queue<byte[]> _received = new Queue<byte[]>();
        private int _handle;
        private int _offset;
        private bool _open;
        private bool _closed;
        private string? _closeReason;
        private TaskCompletionSource<bool>? _connect;
        private TaskCompletionSource<bool>? _receive;

        /// <summary>닫힌 까닭 (브라우저 close 코드 · 이유) — 진단용.</summary>
        public string? CloseReason => _closeReason;

        public Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken)
        {
            if (endpoint.WebSocketUrl is null)
                throw new InvalidOperationException("존 서버가 WebSocket 주소를 알려 주지 않았습니다 (서버 Neo:World:Entry:PublicWebSocketUrl) — WebGL 은 WebSocket 만 쓸 수 있습니다.");
            if (_handle != 0) throw new InvalidOperationException("이미 연결했습니다.");

            EnsureCallbacks();
            _connect = new TaskCompletionSource<bool>();
            _handle = Native.Connect(endpoint.WebSocketUrl);
            Transports[_handle] = this;
            if (cancellationToken.CanBeCanceled)
            {
                var registration = cancellationToken.Register(() =>
                {
                    NeoWorldUnity.CompleteInline(() =>
                    {
                        if (_connect?.TrySetCanceled() == true) Dispose();
                    });
                });
                _connect.Task.ContinueWith(_ => registration.Dispose(), TaskContinuationOptions.ExecuteSynchronously);
            }

            return _connect.Task;
        }

        public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            if (!_open || _closed) return Task.FromException(new IOException("연결이 닫혔습니다."));
            byte[] array;
            int offset;
            if (MemoryMarshal.TryGetArray(data, out var segment) && segment.Array is not null)
            {
                array = segment.Array;
                offset = segment.Offset;
            }
            else
            {
                array = data.ToArray();
                offset = 0;
            }

            return Native.Send(_handle, array, offset, data.Length) < 0
                ? Task.FromException(new IOException("연결이 닫혔습니다."))
                : Task.CompletedTask;
        }

        public Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (_received.Count > 0) return Task.FromResult(Take(buffer.Span));
            if (_closed) return Task.FromResult(0);
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<int>(cancellationToken);

            var waiting = _receive = new TaskCompletionSource<bool>();
            CancellationTokenRegistration registration = default;
            if (cancellationToken.CanBeCanceled)
                registration = cancellationToken.Register(() => NeoWorldUnity.CompleteInline(() => waiting.TrySetCanceled()));
            return Finish(waiting.Task, buffer, registration);
        }

        private async Task<int> Finish(Task<bool> waiting, Memory<byte> buffer, CancellationTokenRegistration registration)
        {
            using (registration)
            {
                await waiting.ConfigureAwait(false);
            }

            return _received.Count > 0 ? Take(buffer.Span) : 0;
        }

        /// <summary>쌓인 메시지를 버퍼가 찰 때까지 옮긴다 (메시지 경계는 신경 쓰지 않는다 — 프레임은 연결 쪽이 나눈다).</summary>
        private int Take(Span<byte> buffer)
        {
            var written = 0;
            while (written < buffer.Length && _received.Count > 0)
            {
                var head = _received.Peek();
                var n = Math.Min(head.Length - _offset, buffer.Length - written);
                head.AsSpan(_offset, n).CopyTo(buffer.Slice(written));
                written += n;
                _offset += n;
                if (_offset == head.Length)
                {
                    _received.Dequeue();
                    _offset = 0;
                }
            }

            return written;
        }

        public void Dispose()
        {
            if (_handle == 0 || _closed) return;
            Native.Close(_handle);
            // 브라우저의 onclose 는 나중에 온다 — 기다리는 쪽은 지금 끝낸다
            NeoWorldUnity.CompleteInline(() => OnClosedCore("disposed"));
        }

        private void OnClosedCore(string reason)
        {
            if (_closed) return;
            _closed = true;
            _open = false;
            _closeReason ??= reason;
            Transports.Remove(_handle);
            _connect?.TrySetException(new IOException("존 서버에 연결하지 못했습니다: " + reason));
            _receive?.TrySetResult(false);
        }

        private static void EnsureCallbacks()
        {
            if (_callbacksSet) return;
            Native.SetCallbacks(OnOpen, OnMessage, OnClose);
            _callbacksSet = true;
        }

        [AOT.MonoPInvokeCallback(typeof(Native.OpenCallback))]
        private static void OnOpen(int handle)
        {
            if (!Transports.TryGetValue(handle, out var transport)) return;
            transport._open = true;
            NeoWorldUnity.CompleteInline(() => transport._connect?.TrySetResult(true));
        }

        [AOT.MonoPInvokeCallback(typeof(Native.MessageCallback))]
        private static void OnMessage(int handle, IntPtr data, int length)
        {
            if (!Transports.TryGetValue(handle, out var transport) || length <= 0) return;
            var bytes = new byte[length];
            Marshal.Copy(data, bytes, 0, length); // JS 가 콜백 뒤 곧 해제한다
            transport._received.Enqueue(bytes);
            NeoWorldUnity.CompleteInline(() => transport._receive?.TrySetResult(true));
        }

        [AOT.MonoPInvokeCallback(typeof(Native.CloseCallback))]
        private static void OnClose(int handle, int code, string reason)
        {
            if (!Transports.TryGetValue(handle, out var transport)) return;
            transport._closeReason = string.IsNullOrEmpty(reason) ? "close " + code : "close " + code + " " + reason;
            NeoWorldUnity.CompleteInline(() => transport.OnClosedCore(transport._closeReason));
        }

        /// <summary>NeoWorldSocket.jslib 의 함수. WebGL 플레이어 밖(에디터 등)에서는 쓸 수 없다 — <see cref="NeoWorldUnity.Options"/> 가 TCP · WebSocket 을 고른다.</summary>
        private static class Native
        {
            public delegate void OpenCallback(int handle);

            public delegate void MessageCallback(int handle, IntPtr data, int length);

            public delegate void CloseCallback(int handle, int code, string reason);

#if UNITY_WEBGL && !UNITY_EDITOR
            [DllImport("__Internal", EntryPoint = "NeoWs_SetCallbacks")]
            public static extern void SetCallbacks(OpenCallback onOpen, MessageCallback onMessage, CloseCallback onClose);

            [DllImport("__Internal", EntryPoint = "NeoWs_Connect")]
            public static extern int Connect(string url);

            [DllImport("__Internal", EntryPoint = "NeoWs_Send")]
            public static extern int Send(int handle, byte[] data, int offset, int length);

            [DllImport("__Internal", EntryPoint = "NeoWs_Close")]
            public static extern void Close(int handle);
#else
            public static void SetCallbacks(OpenCallback onOpen, MessageCallback onMessage, CloseCallback onClose) => throw NotWebGL();

            public static int Connect(string url) => throw NotWebGL();

            public static int Send(int handle, byte[] data, int offset, int length) => throw NotWebGL();

            public static void Close(int handle) => throw NotWebGL();

            private static PlatformNotSupportedException NotWebGL()
                => new PlatformNotSupportedException("NeoWebGLWorldTransport 는 WebGL 플레이어에서만 동작합니다. NeoWorldUnity.Options 를 쓰세요.");
#endif
        }
    }
}
