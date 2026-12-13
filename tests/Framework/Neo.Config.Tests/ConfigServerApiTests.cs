using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Neo.Config.Contracts;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Data.Procedures;

namespace Neo.Config.Tests;

/// <summary>생성한 Service · 엔드포인트 (가짜 저장소, DB 없음): 경로 · operationId · 권한 · 검증 · 상태 코드.</summary>
public sealed class ConfigServerApiTests : IAsyncLifetime
{
    private readonly FakeConfigServerRepository _repository = new();
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        _app = await ConfigTestHost.StartAsync(services =>
        {
            services.AddSingleton<IConfigServerRepository>(_repository);   // AddNeoConfig 는 이미 있는 등록을 그대로 둔다
            services.AddSingleton<IProcedureExecutor>(_ => throw new InvalidOperationException("DB 를 쓰면 안 된다"));
            services.AddNeoConfig();
        });
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public void Endpoints_use_the_operation_ids_from_the_model()
    {
        var names = _app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName)
            .OfType<string>()
            .Order()
            .ToList();

        Assert.Equal(
            [
                "CreateConfigServer", "DeleteConfigLocal", "DeleteConfigServer", "GetConfigList", "GetConfigServer", "GetConfigServerByHostNameServerType",
                "GetConfigServers", "GetConfigValue", "ImportConfigJson", "SetConfigValue", "UpdateConfigServer",
            ],
            names);
    }

    [Fact]
    public async Task Reading_also_requires_login()
    {
        var response = await _app.Client(authenticated: false).GetAsync(ConfigRoutes.ConfigServers);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, _repository.Calls);
    }

    [Fact]
    public async Task Create_get_lookup_update_list_delete()
    {
        var client = _app.Client();

        var created = await client.PostAsJsonAsync(ConfigRoutes.ConfigServers, new SaveConfigServerRequest { ServerType = 2, HostName = "web-01" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var server = (await created.Content.ReadFromJsonAsync<ConfigServerDto>())!;
        Assert.Equal($"/{ConfigRoutes.ConfigServer(server.ConfigServerId)}", created.Headers.Location?.OriginalString);

        Assert.Equal(server, await client.GetFromJsonAsync<ConfigServerDto>(ConfigRoutes.ConfigServer(server.ConfigServerId)));
        Assert.Equal(server, await client.GetFromJsonAsync<ConfigServerDto>(ConfigRoutes.ConfigServerByHostNameServerType("web-01", 2)));

        var updated = await client.PutAsJsonAsync(ConfigRoutes.ConfigServer(server.ConfigServerId),
            new SaveConfigServerRequest { ServerType = 2, HostName = "web-01", ServerNo = 7 });
        Assert.Equal(7, (await updated.Content.ReadFromJsonAsync<ConfigServerDto>())!.ServerNo);

        var page = await client.GetFromJsonAsync<PagedResult<ConfigServerDto>>($"{ConfigRoutes.ConfigServers}?q=web&page=1&size=10");
        Assert.Equal(1, page!.TotalCount);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(ConfigRoutes.ConfigServer(server.ConfigServerId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ConfigRoutes.ConfigServer(server.ConfigServerId))).StatusCode);
    }

    [Fact]
    public Task ETag_and_If_Match_guard_concurrent_updates() => ConfigScenarios.ConcurrencyAsync(_app.Client());

    [Fact]
    public async Task Invalid_request_is_400_with_field_errors_and_never_reaches_the_repository()
    {
        var response = await _app.Client().PostAsJsonAsync(ConfigRoutes.ConfigServers,
            new SaveConfigServerRequest { ServerType = 1, HostName = new string('x', 101) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("hostName", out _), problem.RootElement.ToString());
        Assert.Equal(0, _repository.Calls);
    }

    [Fact]
    public async Task Service_validation_returns_field_details()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IConfigServerService>();

        var result = await service.CreateAsync(new SaveConfigServerRequest { HostName = new string('x', 101) });

        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Contains("hostName", result.Error.Details!.Keys);
    }
}
