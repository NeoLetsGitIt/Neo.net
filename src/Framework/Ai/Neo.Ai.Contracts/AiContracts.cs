using System.Collections.Generic;

namespace Neo.Ai.Contracts;

public static class AiRoutes
{
    /// <summary>GET — 화면의 모델 선택이 쓰는 설정 (<see cref="AiSettingsDto"/>).</summary>
    public const string Settings = "/api/ai/settings";
}

/// <summary>AI 호출 실패 코드 (ProblemDetails 의 code).</summary>
public static class AiErrorCodes
{
    /// <summary>API 키가 없거나 설정이 잘못되어 꺼져 있다.</summary>
    public const string Off = "ai.off";

    /// <summary>모르는 모델 이름을 골랐다.</summary>
    public const string UnknownModel = "ai.unknown_model";

    /// <summary>요청이 너무 크다.</summary>
    public const string TooLarge = "ai.too_large";

    /// <summary>이 사용자(또는 가족 · 팀)의 하루 횟수를 다 썼다.</summary>
    public const string DailyLimit = "ai.daily_limit";

    /// <summary>서비스 전체의 한 달 요금 한도에 닿았다.</summary>
    public const string MonthlyLimit = "ai.monthly_limit";

    /// <summary>모델이 답하지 못했다.</summary>
    public const string Failed = "ai.failed";
}

/// <summary>
/// 화면이 모델 선택을 그리는 데 필요한 것. <see cref="Model"/> 은 고르지 않았을 때 쓰는 저가 모델의 이름,
/// <see cref="OnDevice"/> 는 기기 안의 AI 를 먼저 써도 되는지.
/// </summary>
public sealed record AiSettingsDto(string Model, bool OnDevice, IReadOnlyList<AiModelDto> Models);

/// <summary>고를 수 있는 서버 모델 (싼 것부터). Name 은 요청에 넣는 값, Title 은 화면에 보이는 이름.</summary>
/// <param name="ImageMaxEdge">줄이지 않고 받는 사진의 긴 쪽 (픽셀).</param>
/// <param name="ImageMaxTokens">줄이지 않고 받는 사진의 28×28 픽셀 칸 수.</param>
public sealed record AiModelDto(string Name, string Title, int ImageMaxEdge = 2576, int ImageMaxTokens = 4784);
