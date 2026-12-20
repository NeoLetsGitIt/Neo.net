using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Neo.Economy.Contracts;
using Neo.Identity.Contracts;

namespace Neo.Client;

/// <summary>
/// 프레임워크 DTO 의 System.Text.Json 소스 생성 컨텍스트 (서버와 같은 Web 기본값: camelCase, 대소문자 무시).
/// 리플렉션을 쓰지 않으므로 Unity IL2CPP(AOT) 에서도 코드가 잘려 나가지 않는다.
/// 서비스 DTO 도 같은 방식으로 컨텍스트를 만들어 <see cref="NeoClientOptions.JsonTypeInfoResolvers"/> 에 넣거나, 호출에 JsonTypeInfo 를 넘긴다.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(StoredTokens))]
[JsonSerializable(typeof(TokenResponse))]
[JsonSerializable(typeof(UserDto))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(RegisterRequest))]
[JsonSerializable(typeof(RefreshTokenRequest))]
[JsonSerializable(typeof(GuestLoginRequest))]
[JsonSerializable(typeof(GuestUpgradeRequest))]
[JsonSerializable(typeof(ChangeDisplayNameRequest))]
[JsonSerializable(typeof(ExternalTokenRequest))]
[JsonSerializable(typeof(DeviceCredential))]
[JsonSerializable(typeof(TwoFactorCodeRequest))]
[JsonSerializable(typeof(TwoFactorStatusDto))]
[JsonSerializable(typeof(TwoFactorSetupDto))]
[JsonSerializable(typeof(RecoveryCodesDto))]
[JsonSerializable(typeof(EmailRequest))]
[JsonSerializable(typeof(ChangePasswordRequest))]
[JsonSerializable(typeof(ExternalProviderDto))]
[JsonSerializable(typeof(IReadOnlyList<ExternalProviderDto>))]
[JsonSerializable(typeof(WalletDto))]
[JsonSerializable(typeof(LedgerPageDto))]
[JsonSerializable(typeof(LedgerReceiptDto))]
[JsonSerializable(typeof(LedgerOperationRequest))]
[JsonSerializable(typeof(OnlineUsersPage))]
[JsonSerializable(typeof(OnlineCountDto))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(bool))]
public sealed partial class NeoClientJsonContext : JsonSerializerContext
{
}

/// <summary>서버 ProblemDetails (RFC 7807 + Neo 확장 code · traceId).</summary>
internal sealed class ProblemBody
{
    public string? Title { get; set; }

    public int? Status { get; set; }

    public string? Detail { get; set; }

    public string? Code { get; set; }

    public Dictionary<string, string[]>? Errors { get; set; }

    public string? TraceId { get; set; }

    // 확장 멤버 (서버 Neo.Web · Neo.Identity)
    public int? RetryAfterSeconds { get; set; }

    public string? MinimumVersion { get; set; }

    public string? UpdateUrl { get; set; }

    public string? SanctionReason { get; set; }

    public DateTime? SanctionEndsAtUtc { get; set; }

    public string? AssetKind { get; set; }

    public string? AssetCode { get; set; }

    /// <summary>위에 없는 확장 멤버 (게임 API 가 덧붙인 값) → ApiError.Extensions.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    public long? Required { get; set; }

    public long? Available { get; set; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ProblemBody))]
internal sealed partial class NeoClientInternalJsonContext : JsonSerializerContext
{
}

internal static class NeoJson
{
    /// <summary>
    /// 기본 직렬화 옵션: 사용자 리졸버 → 프레임워크 컨텍스트 → (허용하면) 리플렉션.
    /// 리플렉션 대체는 편하지만 IL2CPP 에서는 link.xml 로 타입을 보존해야 한다.
    /// </summary>
    public static JsonSerializerOptions Create(NeoClientOptions options)
    {
        var resolvers = new List<IJsonTypeInfoResolver>(options.JsonTypeInfoResolvers) { NeoClientJsonContext.Default };
        if (options.AllowReflectionSerialization) resolvers.Add(new DefaultJsonTypeInfoResolver());

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = JsonTypeInfoResolver.Combine(resolvers.ToArray()),
        };
        json.MakeReadOnly();
        return json;
    }
}
