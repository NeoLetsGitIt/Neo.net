using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Config.Web;
using Neo.Data.Procedures;
using Neo.Web;

namespace Neo.Config.Tests;

/// <summary>
/// 설정 API 의 TS 클라이언트(clients/packages/neo-config-api)는 clients/openapi/neo-config.json 에서 생성된다 (docs/ENTITY_CODEGEN.md §11.1).
/// 엔티티 XML · 엔드포인트를 바꾸면 이 테스트가 실패하므로 NEO_UPDATE_OPENAPI=1 로 한 번 돌려 파일을 갱신하고, clients 에서 npm run generate 를 실행한다.
/// 문서는 서비스와 같은 Swagger 설정(AddNeoWeb)으로 만든다 — DB 없이 (가짜 저장소).
/// </summary>
public sealed class ConfigOpenApiContractTests
{
    private const string Title = "Neo.Config API";

    [Fact]
    public async Task Openapi_contract_for_ts_clients_is_up_to_date()
    {
        var actual = Normalize(await OpenApiDocumentAsync());

        var path = Path.Combine(RepositoryRoot(), "clients", "openapi", "neo-config.json");
        if (Environment.GetEnvironmentVariable("NEO_UPDATE_OPENAPI") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"{path} 가 없습니다. NEO_UPDATE_OPENAPI=1 로 테스트를 실행해 만드세요.");
        var expected = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        Assert.True(expected == actual,
            "API 계약이 바뀌었습니다. NEO_UPDATE_OPENAPI=1 dotnet test --filter Openapi_contract 로 clients/openapi/neo-config.json 을 갱신하고 clients 에서 npm run generate 를 실행하세요.");
    }

    [Fact]
    public async Task Contract_has_the_shape_the_ts_client_relies_on()
    {
        using var doc = JsonDocument.Parse(await OpenApiDocumentAsync());
        var root = doc.RootElement;
        var paths = root.GetProperty("paths");
        var schemas = root.GetProperty("components").GetProperty("schemas");

        // operationId = orval 훅 이름 (useGetConfigServers …) — 모델의 operationId 그대로
        Assert.Equal("GetConfigServers", paths.GetProperty("/api/config/servers").GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("CreateConfigServer", paths.GetProperty("/api/config/servers").GetProperty("post").GetProperty("operationId").GetString());
        Assert.Equal("GetConfigServer", paths.GetProperty("/api/config/servers/{configServerId}").GetProperty("get").GetProperty("operationId").GetString());
        var operationIds = paths.EnumerateObject()
            .SelectMany(p => p.Value.EnumerateObject())
            .Select(o => o.Value.GetProperty("operationId").GetString())
            .Order()
            .ToList();
        Assert.Equal(
            [
                "CreateConfigServer", "DeleteConfigLocal", "DeleteConfigServer", "GetConfigList", "GetConfigServer", "GetConfigServerByHostNameServerType",
                "GetConfigServers", "GetConfigValue", "ImportConfigJson", "SetConfigValue", "UpdateConfigServer",
            ],
            operationIds);

        // 목록: 검색 · 페이지 인자, 결과는 PagedResult
        var list = paths.GetProperty("/api/config/servers").GetProperty("get");
        Assert.Equal(["q", "page", "size"], list.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Assert.Equal("#/components/schemas/ConfigServerDtoPagedResult",
            list.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());

        // NOT NULL → required (TS 에서 선택적이 아님), NULL 허용 → nullable, 길이 → maxLength
        var dto = schemas.GetProperty("ConfigServerDto");
        Assert.Contains("hostName", Required(dto));
        Assert.Contains("configServerId", Required(dto));
        var request = schemas.GetProperty("SaveConfigServerRequest");
        Assert.Contains("hostName", Required(request));
        Assert.Equal(100, request.GetProperty("properties").GetProperty("hostName").GetProperty("maxLength").GetInt32());

        // 오류 응답은 ProblemDetails (TS 의 ApiError)
        var create = paths.GetProperty("/api/config/servers").GetProperty("post").GetProperty("responses");
        Assert.True(create.TryGetProperty("201", out _));
        Assert.True(create.TryGetProperty("409", out _));
    }

    private static List<string?> Required(JsonElement schema)
        => schema.TryGetProperty("required", out var required) ? required.EnumerateArray().Select(e => e.GetString()).ToList() : [];

    /// <summary>서비스가 설정 API 를 올렸을 때와 같은 문서: AddNeoWeb 의 Swagger 설정 + MapNeoConfigApi.</summary>
    private static async Task<string> OpenApiDocumentAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddNeoWeb(o => o.ApiTitle = Title);
        builder.Services.AddNeoConfigPolicies();
        builder.Services.AddSingleton<IConfigServerRepository>(new FakeConfigServerRepository());
        builder.Services.AddSingleton<IProcedureExecutor>(_ => throw new InvalidOperationException("DB 를 쓰면 안 된다"));
        builder.Services.AddNeoConfig();

        await using var app = builder.Build();
        app.UseSwagger();
        app.MapNeoConfigApi();
        await app.StartAsync();
        return await app.GetTestClient().GetStringAsync("/swagger/v1/swagger.json");
    }

    private static string Normalize(string json)
    {
        var node = JsonNode.Parse(json)!;
        node.AsObject().Remove("servers");   // 테스트 서버 주소는 계약이 아니다
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .ReplaceLineEndings("\n") + "\n";
    }

    // 저장소 루트 = Directory.Packages.props 가 있는 폴더
    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Packages.props")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("저장소 루트(Directory.Packages.props)를 찾을 수 없습니다.");
    }
}
