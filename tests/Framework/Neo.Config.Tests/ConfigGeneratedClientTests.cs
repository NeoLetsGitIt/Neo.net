using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Neo.Client;
using Neo.Config.Client;
using Neo.Config.Contracts;
using Neo.Data.Procedures;

namespace Neo.Config.Tests;

/// <summary>
/// neo-codegen 의 client 출력으로 만든 ConfigServerApiClient (Neo.Config.Client) 를 실제 엔드포인트에 붙인다 (가짜 저장소, DB 없음):
/// CRUD · 검색 · 페이지 · ETag/If-Match → 412 · 검증 400 · 401.
/// </summary>
public sealed class ConfigGeneratedClientTests : IAsyncLifetime
{
    private readonly FakeConfigServerRepository _repository = new();
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        _app = await ConfigTestHost.StartAsync(services =>
        {
            services.AddSingleton<IConfigServerRepository>(_repository);
            services.AddSingleton<IProcedureExecutor>(_ => throw new InvalidOperationException("DB 를 쓰면 안 된다"));
            services.AddNeoConfig();
        });
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private NeoClient NewClient(bool authenticated = true)
        => new(new NeoClientOptions
        {
            BaseUrl = new Uri("http://localhost/"),
            HttpMessageHandler = new TestUserHandler(_app.GetTestServer().CreateHandler(), authenticated),
            Language = "ko",
            AllowReflectionSerialization = false,   // 생성 소스 생성 컨텍스트만으로 직렬화되는지 (IL2CPP 와 같은 조건)
        });

    [Fact]
    public async Task Crud_search_and_paging_round_trip()
    {
        var servers = NewClient().ConfigServers();

        var created = await servers.CreateAsync(new SaveConfigServerRequest { ServerType = 2, HostName = "web-01" });
        Assert.True(created.IsSuccess, created.Error?.ToString());
        Assert.Equal(201, created.Status);
        Assert.Equal(created.Value.RowVersion, created.Version);   // ETag
        await servers.CreateAsync(new SaveConfigServerRequest { ServerType = 2, HostName = "web-02" });
        await servers.CreateAsync(new SaveConfigServerRequest { ServerType = 3, HostName = "batch-01" });

        var got = await servers.GetAsync(created.Value.ConfigServerId);
        Assert.Equal(created.Value, got.Value);
        Assert.Equal(got.Value.RowVersion, got.Version);
        Assert.Equal(created.Value, (await servers.GetByHostNameServerTypeAsync("web-01", 2)).Value);

        var page = await servers.ListAsync(q: "web", page: 1, size: 1);
        Assert.True(page.IsSuccess, page.Error?.ToString());
        Assert.Equal(2, page.Value.TotalCount);
        Assert.Single(page.Value.Items);
        Assert.Equal(2, page.Value.TotalPages);
        Assert.True(page.Value.HasNext);
        Assert.Equal(3, (await servers.ListAsync()).Value.TotalCount);

        var updated = await servers.UpdateAsync(created.Value.ConfigServerId, new SaveConfigServerRequest { ServerType = 2, HostName = "web-01", ServerNo = 7 }, got.Value.RowVersion);
        Assert.True(updated.IsSuccess, updated.Error?.ToString());
        Assert.Equal(7, updated.Value.ServerNo);
        Assert.NotEqual(got.Value.RowVersion, updated.Value.RowVersion);

        var deleted = await servers.DeleteAsync(created.Value.ConfigServerId, updated.Value.RowVersion);
        Assert.True(deleted.IsSuccess, deleted.Error?.ToString());
        var missing = await servers.GetAsync(created.Value.ConfigServerId);
        Assert.Equal(404, missing.Status);
    }

    [Fact]
    public async Task Stale_row_version_is_412_and_bad_input_is_400_with_field_errors()
    {
        var servers = NewClient().ConfigServers();
        var created = (await servers.CreateAsync(new SaveConfigServerRequest { ServerType = 1, HostName = "db-01" })).Value;
        var request = SaveConfigServerRequest.From(created);
        request.ServerNo = 1;
        Assert.True((await servers.UpdateAsync(created.ConfigServerId, request, created.RowVersion)).IsSuccess);

        var stale = await servers.UpdateAsync(created.ConfigServerId, request, created.RowVersion);   // 앞 수정으로 버전이 바뀌었다
        Assert.True(stale.Error!.IsVersionMismatch);
        Assert.Equal("version_mismatch", stale.Error.Code);
        Assert.True((await servers.DeleteAsync(created.ConfigServerId, created.RowVersion)).Error!.IsVersionMismatch);

        var invalid = await servers.CreateAsync(new SaveConfigServerRequest { ServerType = 1, HostName = new string('x', 101) });
        Assert.Equal(400, invalid.Status);
        Assert.NotNull(invalid.Error!.Field(nameof(SaveConfigServerRequest.HostName)));
    }

    [Fact]
    public async Task Without_login_reads_are_401()
    {
        var result = await NewClient(authenticated: false).ConfigServers().ListAsync();
        Assert.True(result.Error!.IsUnauthorized);
    }

    /// <summary>테스트 호스트의 인증 헤더를 붙인다 (실제 앱은 NeoClient 가 로그인 토큰을 붙인다).</summary>
    private sealed class TestUserHandler(HttpMessageHandler inner, bool authenticated) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (authenticated) request.Headers.Add(ConfigTestHost.UserHeader, "tester");
            return base.SendAsync(request, cancellationToken);
        }
    }
}
