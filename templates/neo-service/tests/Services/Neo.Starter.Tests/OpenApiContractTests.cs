using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Neo.Starter.Tests;

/// <summary>
/// TS 클라이언트(clients/)는 clients/openapi/starter.json 에서 생성된다. API 를 바꾸면 이 테스트가 실패하므로
/// NEO_UPDATE_OPENAPI=1 로 테스트를 한 번 돌려 파일을 갱신하고, clients 에서 npm run generate 를 실행한다.
/// </summary>
public class OpenApiContractTests : IClassFixture<StarterFactory>
{
    private readonly StarterFactory _factory;

    public OpenApiContractTests(StarterFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Openapi_contract_for_ts_clients_is_up_to_date()
    {
        var json = await _factory.CreateClient().GetStringAsync("/swagger/v1/swagger.json");
        var node = JsonNode.Parse(json)!;
        node.AsObject().Remove("servers");
        var actual = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .ReplaceLineEndings("\n") + "\n";

        var path = Path.Combine(RepositoryRoot(), "clients", "openapi", "starter.json");
        if (Environment.GetEnvironmentVariable("NEO_UPDATE_OPENAPI") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"{path} 가 없습니다. NEO_UPDATE_OPENAPI=1 로 테스트를 실행해 만드세요.");
        Assert.True((await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n") == actual,
            "API 계약이 바뀌었습니다. NEO_UPDATE_OPENAPI=1 dotnet test --filter Openapi_contract 로 갱신하고 clients 에서 npm run generate 를 실행하세요.");
    }

    // 저장소 루트 = Directory.Packages.props 가 있는 폴더 (Neo.net 저장소와 neo-solution 저장소 공통)
    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Packages.props")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("저장소 루트(Directory.Packages.props)를 찾을 수 없습니다.");
    }
}
