namespace Neo.Ai;

/// <summary>
/// 설정 <c>Neo:Ai</c>. 호출할 때마다 읽으므로 appsettings 를 고치고 저장하면 다음 호출부터 바뀐다.
/// API 키는 저장소에 두지 않는다 — 환경 변수 <c>Neo__Ai__ApiKey</c> 나 비밀 저장소로 준다. 키가 없으면 AI 기능만 꺼진다.
/// </summary>
public sealed class AiOptions
{
    public const string SectionName = "Neo:Ai";

    public string? ApiKey { get; set; }

    /// <summary>아무것도 고르지 않았을 때 쓰는 모델 (<see cref="Models"/> 의 이름). 저가 모델을 둔다.</summary>
    public string Model { get; set; } = "haiku";

    /// <summary>화면이 기기 안의 AI 를 먼저 써도 되는가. 끄면 모든 기기가 서버 모델을 쓴다.</summary>
    public bool OnDevice { get; set; } = true;

    /// <summary>서비스 전체의 한 달 요금 한도 (달러).</summary>
    public decimal MonthlyLimit { get; set; } = 3;

    /// <summary>한 소유자(회원 · 가족 · 팀)가 하루에 부를 수 있는 횟수.</summary>
    public int DailyLimit { get; set; } = 20;

    /// <summary>하루와 한 달이 바뀌는 기준 시간대.</summary>
    public string TimeZone { get; set; } = "Asia/Seoul";

    /// <summary>지시문 · 스키마를 합친 최대 글자 수 (요금을 미리 계산하려면 상한이 있어야 한다).</summary>
    public int MaxPromptChars { get; set; } = 40_000;

    public int TimeoutSeconds { get; set; } = 90;

    /// <summary>API 주소를 바꿀 때만 (사내 프록시 · 테스트).</summary>
    public string? BaseUrl { get; set; }

    /// <summary>고를 수 있는 모델. 설정에서 값을 고치거나 새 이름을 더할 수 있다.</summary>
    public Dictionary<string, AiModelOptions> Models { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        // 가격은 100만 토큰당 달러 (2026-12-26). Haiku 는 흐린 사진에서 답을 1만 토큰 넘게 쓰기도 한다
        ["haiku"] = new() { Id = "claude-haiku-5-5", Title = "Haiku", InputPrice = 0.1m, OutputPrice = 0.5m, MaxTokens = 16_000 },
        ["sonnet"] = new() { Id = "claude-sonnet-5-6", Title = "Sonnet", InputPrice = 2m, OutputPrice = 10m, MaxTokens = 8_000 },
    };
}

public sealed class AiModelOptions
{
    /// <summary>Claude API 의 모델 ID.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>화면에 보이는 이름. 비우면 설정의 이름.</summary>
    public string? Title { get; set; }

    /// <summary>입력 100만 토큰당 달러.</summary>
    public decimal InputPrice { get; set; }

    /// <summary>출력 100만 토큰당 달러.</summary>
    public decimal OutputPrice { get; set; }

    /// <summary>답(생각 포함)의 최대 토큰.</summary>
    public int MaxTokens { get; set; } = 8_000;

    /// <summary>모델이 줄이지 않고 받는 사진의 긴 쪽 (픽셀). 화면이 이 크기로 줄여 보내야 답의 좌표가 사진과 맞는다. 예전 모델(Haiku 4.5 등)은 1568.</summary>
    public int ImageMaxEdge { get; set; } = 2576;

    /// <summary>모델이 줄이지 않고 받는 사진의 토큰 (28×28 픽셀 한 칸이 1). 예전 모델은 1568.</summary>
    public int ImageMaxTokens { get; set; } = 4784;

    // 0 원짜리 모델이 있으면 한도가 듣지 않으므로 가격이 없으면 쓰지 않는다. 사진 크기가 0 이면 화면이 사진을 만들 수 없다
    internal bool IsValid => Id.Length > 0 && InputPrice > 0 && OutputPrice > 0 && MaxTokens > 0 && ImageMaxEdge > 0 && ImageMaxTokens > 0;

    /// <summary>요금 (100만분의 1 달러).</summary>
    internal long CostMicros(long inputTokens, long outputTokens) => (long)Math.Ceiling(inputTokens * InputPrice + outputTokens * OutputPrice);
}
