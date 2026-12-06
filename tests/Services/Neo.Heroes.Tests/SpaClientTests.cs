using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Neo.Heroes.Tests;

/// <summary>
/// TS 클라이언트 생성용 OpenAPI 계약 (Heroes API). JSON 쿠키 로그인·SPA 폴백 같은 프레임워크 기능은 Neo.Identity.Tests 에서 검증한다.
/// </summary>
public class SpaClientTests : IClassFixture<SpaClientTests.SpaFactory>
{
    private readonly SpaFactory _factory;

    public SpaClientTests(SpaFactory factory)
    {
        _factory = factory;
    }

    /// <summary>wwwroot 를 임시 폴더로 바꿔 /app/index.html (SPA 빌드 결과 대신)을 둔다.</summary>
    public sealed class SpaFactory : WebApplicationFactory<Program>
    {
        public string WebRoot { get; } = Directory.CreateTempSubdirectory("neo-spa-").FullName;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            Directory.CreateDirectory(Path.Combine(WebRoot, "app"));
            File.WriteAllText(Path.Combine(WebRoot, "app", "index.html"), "<!doctype html><div id=\"root\">neo-spa</div>");
            builder.UseSetting("Neo:Database:DatabaseName", "heroes-spa-" + Guid.NewGuid().ToString("N"));
            builder.UseWebRoot(WebRoot);
        }
    }

    private HttpClient Browser() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    /// <summary>
    /// TS 클라이언트(clients/)는 clients/openapi/heroes.json 에서 생성된다. API 를 바꾸면 이 테스트가 실패하므로
    /// NEO_UPDATE_OPENAPI=1 로 테스트를 한 번 돌려 파일을 갱신하고, clients 에서 npm run generate 를 실행한다.
    /// </summary>
    [Fact]
    public async Task Openapi_contract_for_ts_clients_is_up_to_date()
    {
        var json = await Browser().GetStringAsync("/swagger/v1/swagger.json");
        var actual = Normalize(json);

        var path = Path.Combine(RepositoryRoot(), "clients", "openapi", "heroes.json");
        if (Environment.GetEnvironmentVariable("NEO_UPDATE_OPENAPI") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"{path} 가 없습니다. NEO_UPDATE_OPENAPI=1 로 테스트를 실행해 만드세요.");
        var expected = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        Assert.True(expected == actual,
            "API 계약이 바뀌었습니다. NEO_UPDATE_OPENAPI=1 dotnet test --filter Openapi_contract 로 clients/openapi/heroes.json 을 갱신하고 clients 에서 npm run generate 를 실행하세요.");

        // 생성기가 기대하는 핵심 형태 (operationId, 필수 속성)
        using var doc = JsonDocument.Parse(actual);
        Assert.Equal("GetHeroes", doc.RootElement.GetProperty("paths").GetProperty("/api/heroes").GetProperty("get").GetProperty("operationId").GetString());
        var heroRequired = doc.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("HeroDto").GetProperty("required")
            .EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("heroName", heroRequired);
        Assert.DoesNotContain("comicName", heroRequired);   // string? 은 선택
    }

    private static string Normalize(string json)
    {
        var node = JsonNode.Parse(json)!;
        node.AsObject().Remove("servers");   // 테스트 서버 주소는 계약이 아니다
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .ReplaceLineEndings("\n") + "\n";
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Neo.net.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Neo.net.sln 을 찾을 수 없습니다.");
    }
}
