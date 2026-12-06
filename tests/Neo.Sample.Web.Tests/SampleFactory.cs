using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Neo.Sample.Web.Tests;

/// <summary>테스트 클래스마다 별도의 SQLite 메모리 DB (병렬 실행 시 같은 이름의 DB 를 동시에 만들지 않도록).</summary>
public sealed class SampleFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder.UseSetting("Neo:Database:DatabaseName", "sample-test-" + Guid.NewGuid().ToString("N"));
}
