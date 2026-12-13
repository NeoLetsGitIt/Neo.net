using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Neo.Starter.Tests;

/// <summary>
/// 테스트 클래스마다 독립된 SQLite 메모리 DB 를 쓴다 (병렬 실행 시 충돌 방지).
/// WebApplicationFactory 는 Development 환경으로 실행되므로 appsettings.Development.json 에 개발 DB(PostgreSQL 등)를 설정해도
/// 테스트가 그 DB 로 붙지 않게 공급자 · 초기화 방식을 여기서 고정한다.
/// </summary>
public sealed class StarterFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Neo:Database:Provider", "SqliteMemory");
        builder.UseSetting("Neo:Database:ConnectionString", "");
        builder.UseSetting("Neo:Database:InitializeMode", "EnsureCreated");
        builder.UseSetting("Neo:Database:DatabaseName", "starter-test-" + Guid.NewGuid().ToString("N"));
    }
}
