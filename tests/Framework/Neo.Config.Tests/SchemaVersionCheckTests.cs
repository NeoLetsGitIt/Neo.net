using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Neo.Core.Results;
using Neo.Data;
using Neo.Data.Procedures;
using Neo.Data.Sql;

namespace Neo.Config.Tests;

/// <summary>시작할 때 DB 스키마 버전 확인 (docs/ENTITY_CODEGEN.md §10.2) — DB 없이 가짜 연결 · 실행기로.</summary>
public sealed class SchemaVersionCheckTests
{
    [Fact]
    public void Generated_config_schema_knows_every_engine()
    {
        Assert.Equivalent(new[] { DbProvider.SqlServer, DbProvider.PostgreSql, DbProvider.MySql, DbProvider.MariaDb }, ConfigSchema.Version.Expected.Keys, strict: true);
        Assert.All(ConfigSchema.Version.Expected.Values, v => Assert.Matches("^[0-9a-f]{16}$", v));
        Assert.Equal("SchemaVersion", ConfigSchema.VersionCall.Name);
        Assert.Equal("usp_config_schema_version", ConfigSchema.VersionCall.SnakeName(DbProvider.PostgreSql));
        Assert.Empty(ConfigSchema.VersionCall.Parameters);
    }

    [Fact]
    public async Task Matching_version_starts_even_in_fail_mode()
    {
        var executor = new VersionExecutor(ConfigSchema.Version.Expected[DbProvider.PostgreSql]);
        await StartAsync(DbProvider.PostgreSql, executor, SchemaVersionMode.Fail);
        Assert.Equal(1, executor.Calls);
        Assert.Equal("CommonDB", executor.ConnectionName);   // 도메인의 연결 이름으로 부른다
    }

    [Fact]
    public async Task Different_version_fails_in_fail_mode_and_names_both_versions()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(DbProvider.MySql, new VersionExecutor("0000000000000000"), SchemaVersionMode.Fail));
        Assert.Contains(ConfigSchema.Version.Expected[DbProvider.MySql], ex.Message);
        Assert.Contains("0000000000000000", ex.Message);
        Assert.Contains("'CommonDB'", ex.Message);
    }

    [Fact]
    public async Task Missing_version_procedure_is_reported_as_none()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(DbProvider.SqlServer, new VersionExecutor(null), SchemaVersionMode.Fail));
        Assert.Contains("없음", ex.Message);
    }

    [Fact]
    public async Task Warn_and_off_modes_do_not_stop_the_app()
    {
        await StartAsync(DbProvider.MariaDb, new VersionExecutor("0000000000000000"), SchemaVersionMode.Warn);   // 기본: 경고 로그만

        var off = new VersionExecutor("0000000000000000");
        await StartAsync(DbProvider.MariaDb, off, SchemaVersionMode.Off);
        Assert.Equal(0, off.Calls);
    }

    [Fact]
    public async Task Check_reports_each_domain_and_skips_providers_without_a_version()
    {
        var services = Services(DbProvider.PostgreSql, new VersionExecutor("abc"), SchemaVersionMode.Warn).BuildServiceProvider();
        var registration = services.GetRequiredService<SchemaVersionRegistration>();
        var result = await SchemaVersionCheckService.CheckAsync(services, registration);
        Assert.NotNull(result);
        Assert.False(result.Matches);
        Assert.Equal("abc", result.Actual);

        var partial = registration with { Version = registration.Version with { Expected = new Dictionary<DbProvider, string> { [DbProvider.SqlServer] = "x" } } };
        Assert.Null(await SchemaVersionCheckService.CheckAsync(services, partial));   // 이 엔진 출력을 만들지 않은 모델 — 검사하지 않는다
    }

    private static async Task StartAsync(DbProvider provider, VersionExecutor executor, SchemaVersionMode mode)
    {
        await using var services = Services(provider, executor, mode).BuildServiceProvider();
        foreach (var hosted in services.GetServices<IHostedService>())
            await hosted.StartAsync(CancellationToken.None);
    }

    private static ServiceCollection Services(DbProvider provider, VersionExecutor executor, SchemaVersionMode mode)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDbConnectionFactory>(new ProviderOnly(provider));
        services.AddSingleton<IProcedureExecutor>(executor);
        services.AddNeoConfig("CommonDB");
        services.SetNeoSchemaVersionMode(mode);
        return services;
    }

    private sealed class ProviderOnly(DbProvider provider) : IDbConnectionFactory
    {
        public IReadOnlyCollection<string> Names => ["CommonDB"];

        public DbConnection Create(string? name = null) => throw new NotSupportedException();

        public DbProvider GetProvider(string? name = null) => provider;
    }

    /// <summary>버전 프로시저만 흉내 낸다. version 이 null 이면 프로시저가 없는 DB (DbException).</summary>
    private sealed class VersionExecutor(string? version) : IProcedureExecutor
    {
        public int Calls { get; private set; }

        public string? ConnectionName { get; private set; }

        public Task<Result<T>> QuerySingleAsync<T>(ProcedureCall call, ProcArgs args, Func<DbDataReader, T> map, ProcOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            ConnectionName = options?.ConnectionName;
            Assert.Same(ConfigSchema.VersionCall, call);
            if (version is null) throw new MissingProcedure();
            return Task.FromResult(Result.Success((T)(object)version));
        }

        public Task<Result> ExecuteAsync(ProcedureCall call, ProcArgs args, ProcOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<IReadOnlyList<T>>> QueryAsync<T>(ProcedureCall call, ProcArgs args, Func<DbDataReader, T> map, ProcOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class MissingProcedure() : DbException("Could not find stored procedure 'dbo.uspConfigSchemaVersion'.");
}
