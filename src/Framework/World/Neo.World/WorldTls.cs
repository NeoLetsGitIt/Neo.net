using System.IO.Pipelines;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Logging;

namespace Neo.World;

/// <summary>
/// 원시 TCP 에 TLS 를 씌우는 연결 미들웨어. Kestrel 의 <c>UseHttps</c> 를 쓰지 않는 까닭: 그 포트가 서버 주소 목록에 <c>https://</c> 로 올라가
/// <c>UseHttpsRedirection</c> 이 같은 프로세스의 HTTP 요청(게이트웨이 API · WebSocket)을 존 포트로 돌려보낸다.
/// </summary>
internal sealed class WorldTls(ConnectionDelegate next, X509Certificate2 certificate, X509Certificate2Collection? intermediates, ILogger logger)
{
    /// <summary>TLS 를 시작하고 끝내지 않는 연결을 붙잡아 두지 않게.</summary>
    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    // 중간 인증서까지 한 번만 엮어 둔다 (연결마다 체인을 만들지 않게)
    private readonly SslStreamCertificateContext _certificate = SslStreamCertificateContext.Create(certificate, intermediates, offline: true);

    public async Task OnConnectedAsync(ConnectionContext connection)
    {
        var plain = connection.Transport;
        await using var ssl = new SslStream(new DuplexPipeStream(plain), leaveInnerStreamOpen: false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
            timeout.CancelAfter(HandshakeTimeout);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = _certificate }, timeout.Token);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException or ConnectionAbortedException or InvalidOperationException)
        {
            // 평문으로 붙은 클라이언트 · 인증서를 거절한 클라이언트 · 포트 검사
            logger.LogDebug(ex, "월드 TLS 를 시작하지 못했습니다 ({Remote})", connection.RemoteEndPoint);
            return;
        }

        try
        {
            connection.Transport = new TlsPipe(
                PipeReader.Create(ssl, new StreamPipeReaderOptions(leaveOpen: true)),
                PipeWriter.Create(ssl, new StreamPipeWriterOptions(leaveOpen: true)));
            await next(connection);
            await ssl.ShutdownAsync(); // 끝을 알린다 (close_notify) — 상대가 중간에 잘린 것과 가려낸다
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or ConnectionAbortedException)
        {
            // 이미 끊겼다
        }
        finally
        {
            connection.Transport = plain;
        }
    }

    private sealed class TlsPipe(PipeReader input, PipeWriter output) : IDuplexPipe
    {
        public PipeReader Input { get; } = input;

        public PipeWriter Output { get; } = output;
    }

    /// <summary>Kestrel 의 연결 파이프를 <see cref="SslStream"/> 이 읽고 쓸 스트림 하나로.</summary>
    private sealed class DuplexPipeStream(IDuplexPipe pipe) : Stream
    {
        private readonly Stream _input = pipe.Input.AsStream(leaveOpen: true);
        private readonly Stream _output = pipe.Output.AsStream(leaveOpen: true);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _input.Read(buffer, offset, count);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _input.ReadAsync(buffer, offset, count, cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _input.ReadAsync(buffer, cancellationToken);

        public override void Write(byte[] buffer, int offset, int count) => _output.Write(buffer, offset, count);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _output.WriteAsync(buffer, offset, count, cancellationToken);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => _output.WriteAsync(buffer, cancellationToken);

        public override void Flush() => _output.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => _output.FlushAsync(cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
