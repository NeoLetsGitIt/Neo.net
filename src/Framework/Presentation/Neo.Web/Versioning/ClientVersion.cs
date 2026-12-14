using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Web.Errors;

namespace Neo.Web.Versioning;

/// <summary>
/// appsettings 의 "Neo:Web:ClientVersion" 섹션 — 최소 클라이언트 버전. <see cref="Minimum"/> 이 비어 있으면 검사하지 않는다 (기본).
/// <code>
/// "ClientVersion": {
///   "Minimum":    { "android": "1.4.0", "ios": "1.4.1", "default": "1.0.0" },
///   "UpdateUrls": { "android": "https://play.google.com/store/apps/details?id=…", "ios": "https://apps.apple.com/app/id…" }
/// }
/// </code>
/// 클라이언트는 X-Neo-Client-Version 헤더로 "1.4.2 (Unity Android)" 처럼 보낸다 (Neo.Client · @neo/game-client 의 ClientVersion).
/// 괄호 안 플랫폼 글자에 키(android · ios …)가 단어로 들어 있으면 그 최소 버전을, 없으면 "default"(또는 "*")를 쓴다.
/// 낮으면 426 ProblemDetails(code "client.update_required", minimumVersion · updateUrl · platform).
/// 허브 연결도 같은 파이프라인을 지나므로 함께 막힌다 (헤더를 못 다는 브라우저 WebSocket 은 쿼리 <see cref="QueryParameter"/>).
/// </summary>
public sealed class NeoClientVersionOptions
{
    /// <summary>플랫폼 → 최소 버전 (대소문자 무시). "default" 또는 "*" 는 플랫폼이 맞지 않을 때.</summary>
    public Dictionary<string, string> Minimum { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>플랫폼 → 업데이트 주소 (스토어 링크). 426 응답의 updateUrl.</summary>
    public Dictionary<string, string> UpdateUrls { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>버전 헤더가 없거나 읽을 수 없는 요청도 막는다 (기본 false — 웹 브라우저 · 서버 간 호출은 헤더가 없다).</summary>
    public bool RequireHeader { get; set; }

    /// <summary>검사하지 않을 경로 접두사 (헬스 체크는 항상 제외).</summary>
    public string[] ExemptPaths { get; set; } = Array.Empty<string>();

    /// <summary>헤더 대신 쓸 수 있는 쿼리 이름 (헤더를 못 다는 WebSocket).</summary>
    public string QueryParameter { get; set; } = "neo_client_version";

    public bool Enabled => Minimum.Count > 0;

    /// <summary>최소 버전 문자열을 읽는다. 버전이 아니면 InvalidOperationException (시작할 때 — AddNeoWeb).</summary>
    public Dictionary<string, Version> ParseMinimum()
    {
        var parsed = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in Minimum)
        {
            if (!ClientVersionHeader.TryParse(value, out var version, out _))
                throw new InvalidOperationException($"Neo:Web:ClientVersion:Minimum:{key} 값 '{value}' 은(는) 버전이 아닙니다 (예: 1.4.0).");
            parsed[key] = version;
        }

        return parsed;
    }
}

/// <summary>이 엔드포인트는 최소 클라이언트 버전 검사에서 뺀다 (버전 확인 · 공지 API 등).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowAnyClientVersionAttribute : Attribute
{
}

public static class ClientVersionEndpointExtensions
{
    /// <summary>최소 클라이언트 버전 검사에서 뺀다.</summary>
    public static TBuilder AllowAnyClientVersion<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new AllowAnyClientVersionAttribute());
}

/// <summary>X-Neo-Client-Version 값 ("1.4.2 (Unity Android)").</summary>
public static class ClientVersionHeader
{
    public const string Name = "X-Neo-Client-Version";

    /// <summary>
    /// 앞의 버전 숫자와 괄호 안 플랫폼을 읽는다. "v1.4.2-beta+7 (Godot iOS)" → 1.4.2, "Godot iOS".
    /// 숫자 하나("3")는 3.0 으로 본다. 버전을 읽지 못하면 false.
    /// </summary>
    public static bool TryParse(string? value, out Version version, out string? platform)
    {
        version = new Version(0, 0);
        platform = null;
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return false;

        var open = text.IndexOf('(');
        if (open >= 0)
        {
            var close = text.IndexOf(')', open + 1);
            platform = (close > open ? text[(open + 1)..close] : text[(open + 1)..]).Trim();
            if (platform.Length == 0) platform = null;
            text = text[..open].Trim();
        }

        var end = text.IndexOfAny([' ', '-', '+']);
        if (end >= 0) text = text[..end];
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        if (text.Length > 0 && !text.Contains('.', StringComparison.Ordinal)) text += ".0";

        if (!Version.TryParse(text, out var parsed)) return false;
        version = parsed;
        return true;
    }

    /// <summary>플랫폼에 맞는 설정 키. 단어(공백 · 기호로 나눈 조각)가 키와 같거나, 플랫폼 전체가 키와 같으면 맞다. 긴 키를 먼저 본다.</summary>
    public static string? MatchPlatform(string? platform, IEnumerable<string> keys)
    {
        if (string.IsNullOrWhiteSpace(platform)) return null;
        var words = platform.Split([' ', '/', '_', '-', ';', ',', '.'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var key in keys.Where(k => !IsDefaultKey(k)).OrderByDescending(k => k.Length))
        {
            if (string.Equals(platform.Trim(), key, StringComparison.OrdinalIgnoreCase)) return key;
            if (words.Any(w => string.Equals(w, key, StringComparison.OrdinalIgnoreCase))) return key;
        }

        return null;
    }

    internal static bool IsDefaultKey(string key) => key is "*" || string.Equals(key, "default", StringComparison.OrdinalIgnoreCase);
}

/// <summary>최소 클라이언트 버전 검사 (<see cref="NeoClientVersionOptions"/>).</summary>
public sealed class ClientVersionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly NeoWebOptions _web;
    private readonly NeoClientVersionOptions _options;
    private readonly Dictionary<string, Version> _minimum;

    public ClientVersionMiddleware(RequestDelegate next, NeoWebOptions web)
    {
        _next = next;
        _web = web;
        _options = web.ClientVersion;
        _minimum = _options.ParseMinimum();
    }

    public Task InvokeAsync(HttpContext context)
    {
        if (HttpMethods.IsOptions(context.Request.Method) || IsExempt(context)) return _next(context);

        var raw = context.Request.Headers[ClientVersionHeader.Name].ToString();
        if (raw.Length == 0) raw = context.Request.Query[_options.QueryParameter].ToString();

        if (!ClientVersionHeader.TryParse(raw, out var version, out var platform))
        {
            if (!_options.RequireHeader) return _next(context);
            var (_, defaultMinimum) = Resolve(null);
            return Reject(context, "client.version_required", NeoText.Get("neo.error.client_version_required"), defaultMinimum, null, null, null);
        }

        var (key, minimum) = Resolve(platform);
        if (minimum is null || version >= minimum) return _next(context);

        return Reject(context, "client.update_required", NeoText.Get("neo.error.update_required", minimum), minimum, raw, platform, key);
    }

    private (string? Key, Version? Minimum) Resolve(string? platform)
    {
        var key = ClientVersionHeader.MatchPlatform(platform, _minimum.Keys);
        if (key is not null) return (key, _minimum[key]);
        foreach (var candidate in _minimum.Keys)
        {
            if (ClientVersionHeader.IsDefaultKey(candidate)) return (candidate, _minimum[candidate]);
        }

        return (null, null);
    }

    private Task Reject(HttpContext context, string code, string message, Version? minimum, string? current, string? platform, string? key)
    {
        string? updateUrl = null;
        if (key is not null) _options.UpdateUrls.TryGetValue(key, out updateUrl);
        if (updateUrl is null)
        {
            foreach (var (k, url) in _options.UpdateUrls)
            {
                if (ClientVersionHeader.IsDefaultKey(k)) updateUrl = url;
            }
        }

        var error = new Error(code, message)
        {
            Extensions = new Dictionary<string, object?>
            {
                ["minimumVersion"] = minimum?.ToString(),
                ["clientVersion"] = current,
                ["platform"] = platform,
                ["updateUrl"] = updateUrl,
            },
        };
        return ProblemWriter.WriteAsync(context, error, StatusCodes.Status426UpgradeRequired);
    }

    private bool IsExempt(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<AllowAnyClientVersionAttribute>() is not null) return true;
        var path = context.Request.Path;
        if (path.StartsWithSegments(_web.HealthCheckPath, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var prefix in _options.ExemptPaths)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}
