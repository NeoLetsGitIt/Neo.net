using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Neo.Config.Contracts;
using Neo.Core.Paging;
using Neo.Data;
using Neo.Data.Sql;

namespace Neo.Config.Tests;

/// <summary>
/// 엔진과 상관없이 같은 결과여야 하는 엔드포인트 시나리오 (SQL Server · PostgreSQL · MySQL · MariaDB 통합 테스트가 함께 쓴다).
/// 생성 CRUD (서버) 와 손으로 쓴 프로시저 (설정 값) — 엔진 차이는 dialect 와 &lt;Engine&gt; 이 흡수해야 한다.
/// </summary>
internal static class ConfigScenarios
{
    private const string Document = """{"db":{"host":"10.0.0.1","port":1433},"log":{"level":"info"}}""";

    /// <summary>생성 CRUD: 추가 · 조회 · 유니크 조회 · 중복 409 · 목록(검색 · 페이지 · 전체 건수) · 수정 · 삭제 · 404.</summary>
    public static async Task CrudAsync(HttpClient client)
    {
        // 추가 → 201 + Location, DB 기본값(registered_time) 이 채워진 행
        var created = await client.PostAsJsonAsync(ConfigRoutes.ConfigServers, new SaveConfigServerRequest { ServerType = 1, HostName = "web-01" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var server = (await created.Content.ReadFromJsonAsync<ConfigServerDto>())!;
        Assert.True(server.ConfigServerId > 0);
        Assert.Null(server.ServerNo);
        AssertUtcNow(server.RegisteredTime);   // 시각은 모든 엔진에서 UTC (DB 기본값 · C# DateTimeKind.Utc)

        // 조회 · 유니크 키 조회
        Assert.Equal(server, await client.GetFromJsonAsync<ConfigServerDto>(ConfigRoutes.ConfigServer(server.ConfigServerId)));
        Assert.Equal(server, await client.GetFromJsonAsync<ConfigServerDto>(ConfigRoutes.ConfigServerByHostNameServerType("web-01", 1)));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ConfigRoutes.ConfigServerByHostNameServerType("web-01", 9))).StatusCode);

        // 유니크 위반 → 409 (dialect 가 2601 · 2627 / 23505 / 1062 를 Conflict 로)
        var duplicate = await client.PostAsJsonAsync(ConfigRoutes.ConfigServers, new SaveConfigServerRequest { ServerType = 1, HostName = "web-01" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("duplicate", Code(await duplicate.Content.ReadAsStringAsync()));

        // 목록: 검색 · 페이지 · 전체 건수 (SQL Server OUTPUT / 다른 엔진은 결과 행의 total_count)
        await client.PostAsJsonAsync(ConfigRoutes.ConfigServers, new SaveConfigServerRequest { ServerType = 1, HostName = "batch-01" });
        await client.PostAsJsonAsync(ConfigRoutes.ConfigServers, new SaveConfigServerRequest { ServerType = 2, HostName = "web_02" });
        var web = await client.GetFromJsonAsync<PagedResult<ConfigServerDto>>($"{ConfigRoutes.ConfigServers}?q=web&size=1");
        Assert.Equal(2, web!.TotalCount);
        Assert.Single(web.Items);
        var literal = await client.GetFromJsonAsync<PagedResult<ConfigServerDto>>($"{ConfigRoutes.ConfigServers}?q=web_");
        Assert.Equal("web_02", Assert.Single(literal!.Items).HostName);   // _ 는 LIKE 와일드카드가 아니라 문자 그대로
        var upper = await client.GetFromJsonAsync<PagedResult<ConfigServerDto>>($"{ConfigRoutes.ConfigServers}?q=WEB");
        Assert.Equal(2, upper!.TotalCount);   // 검색은 대소문자를 구분하지 않는다 (PostgreSQL 은 ILIKE)

        // 수정 · 없는 대상
        var updated = await client.PutAsJsonAsync(ConfigRoutes.ConfigServer(server.ConfigServerId),
            new SaveConfigServerRequest { ServerType = 1, HostName = "web-01", ServerNo = 7 });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(7, (await updated.Content.ReadFromJsonAsync<ConfigServerDto>())!.ServerNo);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PutAsJsonAsync(ConfigRoutes.ConfigServer(int.MaxValue), new SaveConfigServerRequest { HostName = "x" })).StatusCode);

        // 삭제 → 204, 다시 삭제 → 404
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(ConfigRoutes.ConfigServer(server.ConfigServerId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ConfigRoutes.ConfigServer(server.ConfigServerId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(ConfigRoutes.ConfigServer(server.ConfigServerId))).StatusCode);
    }

    /// <summary>
    /// 동시성 (row_version): GET · POST 는 ETag, PUT · DELETE 는 If-Match — 다르면 412, 형식이 틀리면 400, 없거나 * 면 검사하지 않는다.
    /// 행 버전은 엔진마다 다르게 늘어난다 (SQL Server rowversion = DB 전체 카운터 / 그 밖 + 1) — 값이 아니라 같음 · 다름만 본다.
    /// </summary>
    public static async Task ConcurrencyAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync(ConfigRoutes.ConfigServers, new SaveConfigServerRequest { ServerType = 3, HostName = "etag-01" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var server = (await created.Content.ReadFromJsonAsync<ConfigServerDto>())!;
        var etag = $"\"{server.RowVersion}\"";
        Assert.Equal(etag, created.Headers.ETag?.ToString());

        var read = await client.GetAsync(ConfigRoutes.ConfigServer(server.ConfigServerId));
        Assert.Equal(etag, read.Headers.ETag?.ToString());
        var lookup = await client.GetAsync(ConfigRoutes.ConfigServerByHostNameServerType("etag-01", 3));
        Assert.Equal(etag, lookup.Headers.ETag?.ToString());

        // 맞는 If-Match → 200 + 새 ETag (= 응답의 rowVersion)
        var first = await SendAsync(client, HttpMethod.Put, server.ConfigServerId, etag, new SaveConfigServerRequest { ServerType = 3, HostName = "etag-01", ServerNo = 1 });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var changed = (await first.Content.ReadFromJsonAsync<ConfigServerDto>())!;
        Assert.NotEqual(server.RowVersion, changed.RowVersion);
        Assert.Equal($"\"{changed.RowVersion}\"", first.Headers.ETag?.ToString());

        // 이전 ETag 로 다시 → 412 (먼저 바꾼 사람이 있다), 값은 그대로
        var stale = await SendAsync(client, HttpMethod.Put, server.ConfigServerId, etag, new SaveConfigServerRequest { ServerType = 3, HostName = "etag-01", ServerNo = 2 });
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("version_mismatch", Code(await stale.Content.ReadAsStringAsync()));
        Assert.Equal(1, (await client.GetFromJsonAsync<ConfigServerDto>(ConfigRoutes.ConfigServer(server.ConfigServerId)))!.ServerNo);

        // 약한 ETag 도 받는다 · 형식이 틀리면 400 · 없는 행은 버전과 상관없이 404
        var weak = await SendAsync(client, HttpMethod.Put, server.ConfigServerId, $"W/\"{changed.RowVersion}\"", new SaveConfigServerRequest { ServerType = 3, HostName = "etag-01", ServerNo = 3 });
        Assert.Equal(HttpStatusCode.OK, weak.StatusCode);
        var current = (await weak.Content.ReadFromJsonAsync<ConfigServerDto>())!;
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Put, server.ConfigServerId, "abc", new SaveConfigServerRequest { ServerType = 3, HostName = "etag-01" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, HttpMethod.Put, int.MaxValue, "\"1\"", new SaveConfigServerRequest { HostName = "x" })).StatusCode);

        // If-Match 가 없으면 (또는 *) 검사하지 않는다 — 기존 클라이언트는 그대로 동작
        var blind = await client.PutAsJsonAsync(ConfigRoutes.ConfigServer(server.ConfigServerId), new SaveConfigServerRequest { ServerType = 3, HostName = "etag-01", ServerNo = 4 });
        Assert.Equal(HttpStatusCode.OK, blind.StatusCode);
        var latest = (await blind.Content.ReadFromJsonAsync<ConfigServerDto>())!;
        Assert.NotEqual(current.RowVersion, latest.RowVersion);

        // 삭제: 이전 버전 → 412, 지금 버전 → 204, 다시 → 404
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await SendAsync(client, HttpMethod.Delete, server.ConfigServerId, $"\"{current.RowVersion}\"")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Delete, server.ConfigServerId, $"\"{latest.RowVersion}\"")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, HttpMethod.Delete, server.ConfigServerId, $"\"{latest.RowVersion}\"")).StatusCode);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, int id, string ifMatch, SaveConfigServerRequest? body = null)
    {
        var request = new HttpRequestMessage(method, ConfigRoutes.ConfigServer(id)) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return client.SendAsync(request);
    }

    /// <summary>
    /// 손으로 쓴 프로시저 → 엔드포인트: 문서 등록 · 값 조회(값 · 객체 노드) · 404 · 400(프로시저 메시지) · 409(타입 불일치) ·
    /// 지역 값 · 목록 · 지역 삭제 · C# 직접 호출.
    /// 결과 코드: SQL Server RAISERROR + RETURN n / PostgreSQL RAISE ERRCODE 'CF00n' / MySQL SIGNAL SQLSTATE 'CF00n' → 같은 HTTP 상태.
    /// </summary>
    public static async Task ValuesAsync(WebApplication app)
    {
        var client = app.Client();

        // 전역 문서 등록 → 노드 6개 (/, /db, /db/host, /db/port, /log, /log/level)
        var imported = await client.PostAsJsonAsync(ConfigRoutes.ImportConfigJson,
            new ImportConfigJsonRequest { ServerType = 1, Json = Document, Channel = "config" });
        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
        var import = (await imported.Content.ReadFromJsonAsync<ConfigImportResult>())!;
        Assert.Equal((0, 6), (import.ConfigServerId, import.InsertedNodes));

        // 값 노드 · 객체 노드 (SQL Server OUTPUT @Value · @ValueType / 다른 엔진은 결과 행)
        var port = await client.GetFromJsonAsync<GetConfigValueResult>($"{ConfigRoutes.GetConfigValue}?serverType=1&configPath=/db/port");
        Assert.Equal(new GetConfigValueResult("1433", "number"), port);
        var dbNode = await client.GetFromJsonAsync<GetConfigValueResult>($"{ConfigRoutes.GetConfigValue}?serverType=1&configPath=/db");
        Assert.Equal("""{"host":"10.0.0.1","port":1433}""", dbNode!.Value);

        // 경로 없음 → 404 (SQL Server RETURN 3 / 다른 엔진은 0행),  잘못된 인자 → 400 (프로시저의 메시지)
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{ConfigRoutes.GetConfigValue}?serverType=1&configPath=/nope")).StatusCode);
        var invalid = await client.GetAsync($"{ConfigRoutes.GetConfigValue}?serverType=1&configPath=db");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("configpath", Detail(await invalid.Content.ReadAsStringAsync()).Replace("_", "").ToLowerInvariant());   // @ConfigPath / p_config_path
        // 필수 쿼리(configPath) 없음 → 엔드포인트에서 400
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{ConfigRoutes.GetConfigValue}?serverType=1")).StatusCode);

        // number 노드에 문자열 → 409 + 도메인 오류 키 (코드 4)
        var mismatch = await client.PutAsJsonAsync(ConfigRoutes.SetConfigValue,
            new SetConfigValueRequest { ServerType = 1, ConfigPath = "/db/port", Value = "abc" });
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Equal("config.type_mismatch", Code(await mismatch.Content.ReadAsStringAsync()));

        // 지역 값 (미등록 호스트 → 자동 등록) → 결과 행
        var set = await client.PutAsJsonAsync(ConfigRoutes.SetConfigValue,
            new SetConfigValueRequest { ServerType = 1, ConfigPath = "/log/level", Value = "debug", HostName = "GAME-01" });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var change = (await set.Content.ReadFromJsonAsync<ConfigValueChange>())!;
        Assert.Equal(("global", "info", "debug", "string"), (change.OldSource, change.OldValue, change.NewValue, change.TypeDesc));
        Assert.True(change.ConfigServerId > 0);

        // 목록: 지역 우선 (Recursive 기본값은 프로시저가 정한다 — 보내지 않음)
        var list = (await client.GetFromJsonAsync<List<ConfigEntry>>($"{ConfigRoutes.GetConfigList}?serverType=1&hostName=GAME-01"))!;
        Assert.Equal(["/db/host", "/db/port", "/log/level"], list.Select(e => e.FullKey));
        var level = list.Single(e => e.FullKey == "/log/level");
        Assert.Equal(("local", "debug"), (level.Source, level.Value));
        AssertUtcNow(level.Updated);                                  // 손으로 쓴 SP 가 채운 시각도 UTC
        AssertUtcNow(list.Single(e => e.FullKey == "/db/host").Updated);   // 테이블 기본값
        Assert.Equal("info", (await client.GetFromJsonAsync<GetConfigValueResult>($"{ConfigRoutes.GetConfigValue}?serverType=1&configPath=/log/level"))!.Value);

        // 지역 값 삭제 → 전역으로,  등록되지 않은 호스트 → 404
        var deleted = await client.DeleteAsync($"{ConfigRoutes.DeleteConfigLocal}?hostName=GAME-01&serverType=1");
        Assert.Equal(1, (await deleted.Content.ReadFromJsonAsync<ConfigLocalDeleteResult>())!.DeletedNodes);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{ConfigRoutes.DeleteConfigLocal}?hostName=NOWHERE")).StatusCode);

        // 워커처럼 HTTP 없이 C# 으로 (Bind 하지 않은 인자도 넘길 수 있다)
        await using var scope = app.Services.CreateAsyncScope();
        var procedures = scope.ServiceProvider.GetRequiredService<IConfigStoredProcedures>();
        var children = await procedures.GetConfigListAsync(1, "/db", recursive: false, includeObjects: true);
        Assert.True(children.IsSuccess);
        Assert.Equal(["/db", "/db/host", "/db/port"], children.Value.Select(e => e.FullKey));   // includeObjects: 객체 노드(자기 자신) 포함
        var missing = await procedures.GetConfigValueAsync(1, "/nope");
        Assert.False(missing.IsSuccess);
    }

    /// <summary>
    /// 비밀(secret) 값: API 응답(값 · 객체 JSON · 목록 · 변경 결과)과 로그에서는 가리고, C# 의 revealSecrets 로만 실제 값을 읽는다.
    /// 문서를 다시 등록해도 비밀 표시가 남고, 전역에서 표시하면 남아 있는 지역 값도 가려진다. (서버 종류 2 — ValuesAsync 와 겹치지 않게)
    /// </summary>
    public static async Task SecretsAsync(WebApplication app)
    {
        var client = app.Client();
        const string doc = """{"db":{"host":"10.0.0.1","password":"plain-1"}}""";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(ConfigRoutes.ImportConfigJson,
            new ImportConfigJsonRequest { ServerType = 2, Json = doc, Channel = "config" })).StatusCode);

        // 지역 값(아직 string) → 전역에서 비밀로 표시 (지역 값은 남긴다)
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(ConfigRoutes.SetConfigValue,
            new SetConfigValueRequest { ServerType = 2, ConfigPath = "/db/password", Value = "local-2", HostName = "GAME-02" })).StatusCode);
        var marked = await client.PutAsJsonAsync(ConfigRoutes.SetConfigValue,
            new SetConfigValueRequest { ServerType = 2, ConfigPath = "/db/password", Value = "s3cret-1", Secret = true, ResetLocal = false });
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        var change = (await marked.Content.ReadFromJsonAsync<ConfigValueChange>())!;
        Assert.Equal(("plain-1", null, "secret"), (change.OldValue, change.NewValue, change.TypeDesc));   // 새 값은 응답에 없다

        // API: 값 · 객체 JSON · 목록 모두 가린다 (type 은 secret)
        Assert.Equal(new GetConfigValueResult(null, "secret"),
            await client.GetFromJsonAsync<GetConfigValueResult>($"{ConfigRoutes.GetConfigValue}?serverType=2&configPath=/db/password"));
        Assert.Equal("""{"host":"10.0.0.1","password":null}""",
            (await client.GetFromJsonAsync<GetConfigValueResult>($"{ConfigRoutes.GetConfigValue}?serverType=2&configPath=/db"))!.Value);
        var listed = (await client.GetFromJsonAsync<List<ConfigEntry>>($"{ConfigRoutes.GetConfigList}?serverType=2&hostName=GAME-02"))!;
        var password = listed.Single(e => e.FullKey == "/db/password");
        Assert.Equal(("secret", null, "local"), (password.TypeDesc, password.Value, password.Source));   // 지역 사본도 가려졌다

        // C#: revealSecrets 로만 실제 값 (워커 · IConfiguration 공급자)
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var procedures = scope.ServiceProvider.GetRequiredService<IConfigStoredProcedures>();
            Assert.Null((await procedures.GetConfigValueAsync(2, "/db/password")).Value.Value);
            Assert.Equal("s3cret-1", (await procedures.GetConfigValueAsync(2, "/db/password", revealSecrets: true)).Value.Value);
            Assert.Equal("""{"host":"10.0.0.1","password":"s3cret-1"}""", (await procedures.GetConfigValueAsync(2, "/db", revealSecrets: true)).Value.Value);
            var local = await procedures.GetConfigListAsync(2, "/db", hostName: "GAME-02", revealSecrets: true);
            Assert.Equal("local-2", local.Value.Single(e => e.FullKey == "/db/password").Value);

            // 문서를 다시 등록해도 비밀 표시는 남는다
            Assert.True((await procedures.ImportConfigJsonAsync(2, """{"db":{"host":"10.0.0.1","password":"s3cret-2"}}""", channel: "config")).IsSuccess);
            Assert.Equal(new GetConfigValueResult(null, "secret"), (await procedures.GetConfigValueAsync(2, "/db/password")).Value);
            Assert.Equal("s3cret-2", (await procedures.GetConfigValueAsync(2, "/db/password", revealSecrets: true)).Value.Value);

            // 해제하면 값 모양으로 타입이 돌아오고 다시 보인다
            var unmarked = await procedures.SetConfigValueAsync(2, "/db/password", "visible", secret: false);
            Assert.Equal(("string", "visible"), (unmarked.Value.TypeDesc, unmarked.Value.NewValue));
            Assert.Equal("visible", (await procedures.GetConfigValueAsync(2, "/db/password")).Value.Value);
        }

        // 로그에도 비밀 값은 남지 않는다 (문서 원문 · 설정한 값)
        var factory = app.Services.GetRequiredService<IDbConnectionFactory>();
        await using var connection = factory.Create("CommonDB");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        var table = factory.GetProvider("CommonDB") == DbProvider.SqlServer ? "dbo.LogConfigRequest" : "log_config_request";
        command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE server_type = 2 AND value LIKE '%s3cret%'";
        Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>UTC 로 표시되고 지금 UTC 시각 근처 (지역 시각이 섞이면 시간대만큼 벗어난다).</summary>
    private static void AssertUtcNow(DateTime value)
    {
        Assert.Equal(DateTimeKind.Utc, value.Kind);
        Assert.InRange(value, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(5));
    }

    private static string? Code(string problem) => Property(problem, "code");

    private static string Detail(string problem) => Property(problem, "detail") ?? problem;

    private static string? Property(string problem, string name)
    {
        using var json = JsonDocument.Parse(problem);
        return json.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
    }
}
