using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Neo.Heroes.Tests;

/// <summary>테스트 클래스마다 독립된 SQLite 메모리 DB 를 쓰도록 이름을 바꾼다 (병렬 실행 시 충돌 방지).</summary>
public sealed class HeroesFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder.UseSetting("Neo:Database:DatabaseName", "heroes-test-" + Guid.NewGuid().ToString("N"));
}
