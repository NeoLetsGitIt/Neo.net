using System.Diagnostics;

namespace Neo.Core.Diagnostics;

/// <summary>
/// 프레임워크 공통 추적 소스. OpenTelemetry 에서 <see cref="SourceName"/> 을 등록하면
/// 디스패처 명령/조회 등이 트레이스 스팬으로 수집된다 (Neo.Observability 가 자동 등록).
/// </summary>
public static class NeoDiagnostics
{
    public const string SourceName = "Neo";

    public static readonly ActivitySource ActivitySource = new(SourceName, "1.0.0");
}
