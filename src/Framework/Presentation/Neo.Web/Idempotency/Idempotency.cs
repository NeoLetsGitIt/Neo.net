using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Infrastructure.Idempotency;
using Neo.Web.Errors;

namespace Neo.Web.Idempotency;

/// <summary>appsettings 의 "Neo:Web:Idempotency" 섹션.</summary>
public sealed class NeoIdempotencyOptions
{
    /// <summary>끝난 요청의 응답을 보관하는 시간 (이 시간 안에 같은 키로 오면 저장한 응답을 돌려준다). 기본 24시간.</summary>
    public TimeSpan Ttl { get; set; } = TimeSpan.FromHours(24);

    /// <summary>"처리 중" 표시가 남는 최대 시간 — 처리하던 서버가 죽어도 이 시간이 지나면 같은 키로 다시 처리할 수 있다. 기본 1분.</summary>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>키 최대 길이 (기본 128 — GUID · ULID 가 충분히 들어간다).</summary>
    public int MaxKeyLength { get; set; } = 128;

    /// <summary>이보다 큰 응답 본문은 저장하지 않는다 (상태 코드 · 헤더만 되돌려 준다). 기본 256KB.</summary>
    public int MaxStoredResponseBytes { get; set; } = 256 * 1024;

    /// <summary>저장했다가 되돌려 줄 응답 헤더 (Content-Type 은 항상).</summary>
    public string[] ReplayHeaders { get; set; } = { "ETag", "Location", "Content-Language" };
}

/// <summary>
/// 이 엔드포인트는 Idempotency-Key 를 지원한다 — 같은 사용자가 같은 키로 다시 보내면 처리하지 않고 처음 응답(2xx)을 돌려준다.
/// Minimal API 는 <see cref="IdempotencyEndpointExtensions.RequireIdempotency{TBuilder}"/>, 컨트롤러는 이 특성.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IdempotentAttribute : Attribute
{
    /// <summary>키가 없으면 400 (기본 false — 키가 없으면 평소처럼 처리).</summary>
    public bool Required { get; set; }
}

public static class IdempotencyEndpointExtensions
{
    /// <summary>엔드포인트에 Idempotency-Key 처리를 붙인다 (결제 · 구매 · 보상 수령처럼 두 번 처리되면 안 되는 POST · PUT · PATCH · DELETE).</summary>
    public static TBuilder RequireIdempotency<TBuilder>(this TBuilder builder, bool required = false) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new IdempotentAttribute { Required = required });

    /// <summary>
    /// 이 요청의 Idempotency-Key (없으면 null). 핸들러가 같은 키를 업무 쪽 참조 ID 로 쓸 때 — 예: 원장 작업의 참조 ID
    /// (미들웨어가 재요청을 먼저 막지만, 저장소가 만료된 뒤 다시 와도 원장이 한 번만 반영한다).
    /// </summary>
    public static string? GetIdempotencyKey(this HttpContext context)
        => context.Request.Headers[IdempotencyMiddleware.HeaderName].ToString() is { Length: > 0 } key ? key.Trim() : null;
}

/// <summary>
/// Idempotency-Key 처리. <see cref="IdempotentAttribute"/> 가 붙은 엔드포인트의 POST · PUT · PATCH · DELETE 에만 동작한다.
/// <list type="bullet">
/// <item>키의 범위는 사용자 (로그인 안 한 요청은 IP) — 다른 사용자의 키와 섞이지 않는다</item>
/// <item>처음 요청: 처리하고 2xx 응답을 저장한다. 실패(2xx 가 아닌 응답 · 예외)는 저장하지 않는다 — 같은 키로 다시 보내면 다시 처리한다</item>
/// <item>같은 키 · 같은 요청: 저장한 응답을 그대로 (헤더 Idempotent-Replayed: true)</item>
/// <item>같은 키 · 아직 처리 중: 409 idempotency.in_progress (Retry-After: 1)</item>
/// <item>같은 키 · 다른 요청(메서드 · 경로 · 쿼리 · 본문이 다름): 422 idempotency.key_reused</item>
/// </list>
/// </summary>
public sealed class IdempotencyMiddleware
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeader = "Idempotent-Replayed";

    private readonly RequestDelegate _next;
    private readonly NeoIdempotencyOptions _options;
    private readonly ILogger<IdempotencyMiddleware> _logger;

    public IdempotencyMiddleware(RequestDelegate next, NeoWebOptions options, ILogger<IdempotencyMiddleware> logger)
    {
        _next = next;
        _options = options.Idempotency;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, IIdempotencyStore store)
    {
        var attribute = context.GetEndpoint()?.Metadata.GetMetadata<IdempotentAttribute>();
        if (attribute is null || !IsUnsafe(context.Request.Method))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var key = context.Request.Headers[HeaderName].ToString();
        if (key.Length == 0)
        {
            if (attribute.Required)
                await ProblemWriter.WriteAsync(context, KeyError("idempotency.key_required", NeoText.Get("neo.error.idempotency_key_required"))).ConfigureAwait(false);
            else
                await _next(context).ConfigureAwait(false);
            return;
        }

        if (!IsValidKey(key, _options.MaxKeyLength))
        {
            await ProblemWriter.WriteAsync(context, KeyError("idempotency.key_invalid", NeoText.Get("neo.error.idempotency_key_invalid", _options.MaxKeyLength))).ConfigureAwait(false);
            return;
        }

        var storeKey = StoreKey(context, key);
        var fingerprint = await FingerprintAsync(context.Request, context.RequestAborted).ConfigureAwait(false);
        var begin = await store.TryBeginAsync(storeKey, fingerprint, _options.LockTimeout, context.RequestAborted).ConfigureAwait(false);

        if (!begin.Acquired)
        {
            await RespondToExistingAsync(context, begin.Existing!, fingerprint).ConfigureAwait(false);
            return;
        }

        var token = begin.Token!;
        var original = context.Response.Body;
        var capture = new CaptureStream(original, _options.MaxStoredResponseBytes);
        context.Response.Body = capture;
        var completed = false;
        try
        {
            await _next(context).ConfigureAwait(false);

            if (context.Response.StatusCode is >= 200 and < 300)
                completed = await TryCompleteAsync(store, storeKey, token, fingerprint, context, capture).ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = original;
            if (!completed)
            {
                try
                {
                    await store.ReleaseAsync(storeKey, token, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // 처리 중 표시는 LockTimeout 이 지나면 사라진다
                    _logger.LogWarning(ex, "멱등 키 해제 실패 — {Timeout} 뒤 만료된다", _options.LockTimeout);
                }
            }
        }
    }

    private async Task<bool> TryCompleteAsync(IIdempotencyStore store, string storeKey, string token, string fingerprint, HttpContext context, CaptureStream capture)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _options.ReplayHeaders)
        {
            if (context.Response.Headers.TryGetValue(name, out var value) && value.Count > 0) headers[name] = value.ToString();
        }

        var record = new IdempotencyRecord
        {
            Fingerprint = fingerprint,
            StatusCode = context.Response.StatusCode,
            ContentType = context.Response.ContentType,
            Headers = headers,
            Body = capture.Overflowed ? null : capture.ToArray(),
            BodyOmitted = capture.Overflowed,
        };

        try
        {
            if (await store.CompleteAsync(storeKey, token, record, _options.Ttl, CancellationToken.None).ConfigureAwait(false)) return true;
            _logger.LogWarning("멱등 키 처리가 LockTimeout({Timeout})보다 오래 걸려 응답을 저장하지 못했다 — 같은 키의 재요청은 다시 처리된다", _options.LockTimeout);
        }
        catch (Exception ex)
        {
            // 응답은 이미 나갔다 — 저장 실패로 요청을 실패시키지 않는다
            _logger.LogError(ex, "멱등 키 응답 저장 실패 — 같은 키의 재요청은 다시 처리된다");
        }

        return false;
    }

    private static async Task RespondToExistingAsync(HttpContext context, IdempotencyRecord existing, string fingerprint)
    {
        if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            var error = new Error("idempotency.key_reused", NeoText.Get("neo.error.idempotency_key_reused"));
            await ProblemWriter.WriteAsync(context, error, StatusCodes.Status422UnprocessableEntity).ConfigureAwait(false);
            return;
        }

        if (!existing.Completed)
        {
            context.Response.Headers.RetryAfter = "1";
            var error = Error.Conflict("idempotency.in_progress", NeoText.Get("neo.error.idempotency_in_progress"));
            await ProblemWriter.WriteAsync(context, error, StatusCodes.Status409Conflict).ConfigureAwait(false);
            return;
        }

        context.Response.StatusCode = existing.StatusCode;
        if (existing.ContentType is not null) context.Response.ContentType = existing.ContentType;
        if (existing.Headers is not null)
        {
            foreach (var header in existing.Headers) context.Response.Headers[header.Key] = header.Value;
        }

        context.Response.Headers[ReplayedHeader] = "true";
        if (existing.Body is { Length: > 0 } body)
        {
            context.Response.ContentLength = body.Length;
            await context.Response.Body.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
        }
    }

    private static Error KeyError(string code, string message)
        => new(code, message, ErrorType.Validation) { Details = new Dictionary<string, string[]> { [HeaderName] = [message] } };

    private static bool IsUnsafe(string method)
        => HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    /// <summary>1 ~ max 자의 보이는 ASCII (0x21 ~ 0x7E).</summary>
    public static bool IsValidKey(string key, int maxLength)
    {
        if (key.Length == 0 || key.Length > maxLength) return false;
        foreach (var c in key)
        {
            if (c < 0x21 || c > 0x7E) return false;
        }

        return true;
    }

    /// <summary>저장소 키: 범위(사용자 · 익명이면 IP)와 키의 SHA-256 — 길이가 일정하고 원래 키가 저장소에 드러나지 않는다.</summary>
    private static string StoreKey(HttpContext context, string key)
    {
        var userId = ProblemWriter.UserIdOf(context);
        var scope = userId is not null ? "u:" + userId : "ip:" + context.Connection.RemoteIpAddress;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\n" + key)));
    }

    /// <summary>메서드 · 경로 · 쿼리 · 본문의 SHA-256. 본문은 다시 읽을 수 있게 버퍼링한다.</summary>
    private static async Task<string> FingerprintAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{request.Method} {request.PathBase}{request.Path}{request.QueryString}\n")));

        request.EnableBuffering();
        var buffer = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0) hash.AppendData(buffer, 0, read);
        request.Body.Position = 0;

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>응답을 그대로 흘려보내면서 최대 크기까지 복사해 둔다.</summary>
    private sealed class CaptureStream : Stream
    {
        private readonly Stream _inner;
        private readonly int _max;
        private readonly MemoryStream _copy = new();

        public CaptureStream(Stream inner, int max)
        {
            _inner = inner;
            _max = max;
        }

        public bool Overflowed { get; private set; }

        public byte[] ToArray() => _copy.ToArray();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => _inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Copy(buffer.AsSpan(offset, count));
            _inner.Write(buffer, offset, count);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Copy(buffer.AsSpan(offset, count));
            return _inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Copy(buffer.Span);
            return _inner.WriteAsync(buffer, cancellationToken);
        }

        private void Copy(ReadOnlySpan<byte> data)
        {
            if (Overflowed) return;
            if (_copy.Length + data.Length > _max)
            {
                Overflowed = true;
                _copy.SetLength(0);
                return;
            }

            _copy.Write(data);
        }
    }
}
