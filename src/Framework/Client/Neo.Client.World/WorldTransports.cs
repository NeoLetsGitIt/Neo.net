using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Neo.Client.World;

/// <summary>
/// 존 서버와 바이트를 주고받는 길. 기본은 TCP(<see cref="TcpWorldTransport"/>), 원시 소켓이 없는 곳(브라우저 · Unity WebGL)은 WebSocket.
/// 보내기는 한 번에 하나씩만 불린다 (<see cref="WorldConnection"/> 이 순서를 지킨다). 받기는 한 작업에서만 부른다.
/// </summary>
public interface IWorldTransport : IDisposable
{
    Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken);

    /// <summary>프레임 하나 이상을 보낸다.</summary>
    Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    /// <summary>받은 바이트 수 (0 = 서버가 닫았다). 프레임 경계와 맞지 않을 수 있다.</summary>
    Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken);
}

/// <summary>
/// TCP (Nagle 끔). 서버가 TLS 를 받으면(<see cref="WorldEndpoint.Tls"/>) TLS 로 붙는다 — 인증서는 운영체제의 신뢰 목록과 <see cref="WorldEndpoint.Host"/> 이름으로 확인하고,
/// 지문을 주면 그 인증서만 받는다. 확인에 실패하면 <see cref="System.Security.Authentication.AuthenticationException"/> (평문으로 다시 붙지 않는다).
/// 이름에 주소가 여럿이면(IPv6 · IPv4) 운영체제가 준 순서대로 0.25초 간격을 두고 시도해 먼저 붙은 것을 쓴다 —
/// Unity(Mono)의 <c>TcpClient</c> 는 IPv4 소켓만 만들어 IPv6 만 있는 망(NAT64 모바일 망)에서 붙지 못한다.
/// </summary>
public sealed class TcpWorldTransport : IWorldTransport
{
    private static readonly TimeSpan NextAddressDelay = TimeSpan.FromMilliseconds(250);

    private readonly string[]? _pinned;
    private Socket? _socket;
    private Stream? _stream;

    public TcpWorldTransport()
        : this(null)
    {
    }

    /// <param name="pinnedCertificates">받아들일 서버 인증서의 SHA-256 지문 (<see cref="WorldConnectionOptions.TlsPinnedCertificates"/>). 없으면 보통의 인증서 확인.</param>
    public TcpWorldTransport(IReadOnlyList<string>? pinnedCertificates)
        => _pinned = pinnedCertificates is { Count: > 0 } ? pinnedCertificates.Select(Normalize).ToArray() : null;

    public async Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken)
    {
        var socket = _socket = await ConnectAnyAsync(endpoint.Host, endpoint.Port, cancellationToken).ConfigureAwait(false);
        RemoteAddress = (socket.RemoteEndPoint as IPEndPoint)?.Address;
        using (cancellationToken.Register(() => socket.Dispose()))
        {
            try
            {
                var stream = new NetworkStream(socket, ownsSocket: true);
                _stream = endpoint.Tls ? await AuthenticateAsync(stream, endpoint.Host, cancellationToken).ConfigureAwait(false) : stream;
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is not OperationCanceledException)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }
    }

    /// <summary>붙은 서버 주소 — UDP 이동 채널도 이 주소로 보낸다.</summary>
    internal IPAddress? RemoteAddress { get; private set; }

    private static async Task<Socket> ConnectAnyAsync(string host, int port, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var attempts = new List<Task<Socket>>();
        try
        {
            var resolve = Dns.GetHostAddressesAsync(host);
            await Task.WhenAny(resolve, Task.Delay(Timeout.Infinite, stop.Token)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var addresses = await resolve.ConfigureAwait(false);
            Exception error = new SocketException((int)SocketError.HostNotFound);
            for (var next = 0; next < addresses.Length || attempts.Count > 0;)
            {
                if (next < addresses.Length)
                {
                    attempts.Add(ConnectOneAsync(addresses[next++], port, stop.Token));
                }

                // 다음 주소가 남아 있으면 잠깐만, 없으면 끝날 때까지 기다린다
                var finished = Task.WhenAny(attempts);
                await Task.WhenAny(finished, Task.Delay(next < addresses.Length ? NextAddressDelay : Timeout.InfiniteTimeSpan, stop.Token)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!finished.IsCompleted)
                {
                    continue;
                }

                var attempt = await finished.ConfigureAwait(false);
                attempts.Remove(attempt);
                try
                {
                    return await attempt.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                {
                    error = ex;
                }
            }

            throw error;
        }
        finally
        {
            stop.Cancel();
            foreach (var late in attempts)
            {
                _ = late.ContinueWith(static t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion)
                    {
                        t.Result.Dispose();
                    }
                    else
                    {
                        _ = t.Exception; // 진 시도의 오류는 본 것으로
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    private static async Task<Socket> ConnectOneAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.NoDelay = true;
            using (cancellationToken.Register(() => socket.Dispose()))
            {
                await socket.ConnectAsync(new IPEndPoint(address, port)).ConfigureAwait(false);
            }

            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<Stream> AuthenticateAsync(NetworkStream stream, string host, CancellationToken cancellationToken)
    {
        var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
        try
        {
            var options = new SslClientAuthenticationOptions { TargetHost = host };
            if (_pinned is not null)
            {
                options.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null && IsPinned(certificate);
            }

            await ssl.AuthenticateAsClientAsync(options, cancellationToken).ConfigureAwait(false);
            return ssl;
        }
        catch
        {
            ssl.Dispose();
            throw;
        }
    }

    private bool IsPinned(X509Certificate certificate)
    {
        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(certificate.GetRawCertData())).Replace("-", "");
        return Array.IndexOf(_pinned!, hash) >= 0;
    }

    /// <summary><c>AB:CD:…</c> · <c>AB-CD-…</c> · 소문자 · 빈칸을 받는다 (openssl · .NET · 브라우저가 보여 주는 꼴).</summary>
    private static string Normalize(string fingerprint)
    {
        var hex = fingerprint.Replace(":", "").Replace("-", "").Replace(" ", "").ToUpperInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit)
            ? hex
            : throw new ArgumentException($"SHA-256 인증서 지문(16진수 64자)이 아닙니다: {fingerprint}", nameof(fingerprint));
    }

    public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        => Stream.WriteAsync(data, cancellationToken).AsTask();

    public async Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        => await Stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

    private Stream Stream => _stream ?? throw new InvalidOperationException("연결하지 않았습니다.");

    public void Dispose()
    {
        _stream?.Dispose();
        _socket?.Dispose();
    }
}

/// <summary>WebSocket (바이너리 메시지 — 서버 Neo:World:WebSocketPath). <c>ClientWebSocket</c> 이 있는 곳(데스크톱 · 모바일 · Godot).</summary>
public sealed class WebSocketWorldTransport : IWorldTransport
{
    private readonly ClientWebSocket _socket = new();

    public async Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken)
    {
        if (endpoint.WebSocketUrl is null)
        {
            throw new InvalidOperationException("존 서버가 WebSocket 주소를 알려 주지 않았습니다 (서버 Neo:World:Entry:PublicWebSocketUrl).");
        }

        await _socket.ConnectAsync(new Uri(endpoint.WebSocketUrl), cancellationToken).ConfigureAwait(false);
    }

    public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        => _socket.SendAsync(data, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken).AsTask();

    public async Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (true)
        {
            ValueWebSocketReceiveResult result;
            try
            {
                result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (WebSocketException ex)
            {
                throw new IOException(ex.Message, ex);
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return 0;
            }

            if (result.Count > 0)
            {
                return result.Count;
            }
        }
    }

    public void Dispose() => _socket.Dispose();
}
