using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Neo.Config.Configuration;
using Neo.Config.Contracts;

namespace Neo.Config.Tests;

/// <summary>
/// 워커(ASP.NET 없는 일반 호스트)가 <c>builder.Configuration.AddNeoConfig()</c> 로 CommonDB 설정을 읽는다 — 엔진과 상관없이 같은 결과.
/// 전역 문서 + 이 호스트의 지역 값 → 옵션 바인딩 → BackgroundService, DB 값을 바꾸면 IOptionsMonitor 가 새 값을 받는다.
/// </summary>
internal static class ConfigWorkerScenario
{
    private const string HostName = "WORKER-01";

    private const string Document = """{"worker":{"name":"mailer","batch":10,"enabled":true,"targets":["smtp-a","smtp-b"]},"db":{"port":1433}}""";

    public sealed class WorkerSettings
    {
        public string Name { get; set; } = "";

        public int Batch { get; set; }

        public bool Enabled { get; set; }

        public List<string> Targets { get; set; } = [];
    }

    /// <summary>시작할 때 받은 설정을 남기는 워커.</summary>
    private sealed class Worker(IOptions<WorkerSettings> options, Started started) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            started.Settings.TrySetResult(options.Value);
            return Task.CompletedTask;
        }
    }

    private sealed class Started
    {
        public TaskCompletionSource<WorkerSettings> Settings { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <param name="database">CommonDB 연결 등록 (연결 이름 "CommonDB") — 예: <c>s =&gt; s.AddNeoPostgreSqlConnection(cs, "CommonDB")</c>.</param>
    public static async Task RunAsync(Action<IServiceCollection> database)
    {
        // 준비: 전역 문서 + 이 호스트의 지역 값 (batch 10 → 20)
        var admin = new ServiceCollection();
        database(admin);
        admin.AddNeoConfig("CommonDB");
        await using var adminServices = admin.BuildServiceProvider();
        var procedures = adminServices.GetRequiredService<IConfigStoredProcedures>();
        Assert.True((await procedures.ImportConfigJsonAsync(1, Document, channel: "config")).IsSuccess);
        Assert.True((await procedures.SetConfigValueAsync(1, "/worker/batch", "20", hostName: HostName)).IsSuccess);

        // 워커: 설정을 DB 에서 (앱 DI 보다 먼저) 읽고, 옵션으로 바인딩
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddNeoConfig(o =>
        {
            o.ServerType = 1;
            o.HostName = HostName;
            o.Path = "/worker";
            o.Database = database;
            o.ConnectionName = "CommonDB";
            o.ReloadInterval = TimeSpan.FromMilliseconds(200);
        });
        builder.Services.Configure<WorkerSettings>(builder.Configuration.GetSection("worker"));
        builder.Services.AddSingleton<Started>();
        builder.Services.AddHostedService<Worker>();
        using var host = builder.Build();
        await host.StartAsync();

        try
        {
            var settings = await host.Services.GetRequiredService<Started>().Settings.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(("mailer", 20, true), (settings.Name, settings.Batch, settings.Enabled));   // batch 는 지역 값
            Assert.Equal(["smtp-a", "smtp-b"], settings.Targets);                                       // list → 배열 바인딩
            Assert.Null(builder.Configuration["db:port"]);                                              // Path 밖은 읽지 않는다

            // DB 값을 바꾸면 다음 다시 읽기에서 IOptionsMonitor 가 새 값을 받는다
            var monitor = host.Services.GetRequiredService<IOptionsMonitor<WorkerSettings>>();
            var changed = new TaskCompletionSource<WorkerSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = monitor.OnChange(s => { if (s.Name == "sender") changed.TrySetResult(s); });
            Assert.True((await procedures.SetConfigValueAsync(1, "/worker/name", "sender")).IsSuccess);
            var reloaded = await changed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(("sender", 20), (reloaded.Name, reloaded.Batch));
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
