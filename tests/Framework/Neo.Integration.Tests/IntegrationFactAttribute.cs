namespace Neo.Integration.Tests;

/// <summary>환경 변수가 설정된 경우에만 실행되는 테스트 (CI 의 integration 작업 또는 docker compose 로 인프라를 띄운 로컬).</summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute(string environmentVariable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(environmentVariable)))
            Skip = $"{environmentVariable} 미설정 — 실제 서버 통합 테스트를 건너뜁니다.";
    }
}

internal static class Env
{
    public static string Get(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"{name} 환경 변수가 필요합니다.");

    public static string? Optional(string name) => Environment.GetEnvironmentVariable(name);

    public static string Unique(string prefix) => $"{prefix}{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 12, prefix.Length + 32)];
}
