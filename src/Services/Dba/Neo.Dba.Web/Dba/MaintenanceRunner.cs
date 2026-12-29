using System.Collections.Concurrent;

namespace Neo.Dba.Web.Dba;

/// <summary>실행하지 않고 만든 계획. 승인은 이 계획에 대해서만 할 수 있다.</summary>
public sealed record MaintenancePlan(Guid Id, string Server, ProcedureInfo Info, IReadOnlyDictionary<string, string> Values, ExecutionResult Result, DateTimeOffset CreatedAt)
{
    /// <summary>실행될 명령 수 (status = PLANNED).</summary>
    public int Commands => Count("PLANNED");

    /// <summary>프로시저 안에서 실행할 수 없어 사람이 직접 실행할 명령 수 (status = MANUAL).</summary>
    public int ManualCommands => Count("MANUAL");

    /// <summary>직접 실행할 명령을 한 줄에 하나씩. 표에서는 긴 명령이 접히므로 복사하기 쉽게 따로 보여 준다.</summary>
    public string ManualScript => string.Join('\n', Result.Tables.Where(t => t.IndexOf("command") >= 0 && t.IndexOf("status") >= 0)
        .SelectMany(t => t.Rows.Where(r => r[t.IndexOf("status")] == "MANUAL").Select(r => r[t.IndexOf("command")])));

    public bool CanApprove => Result.Error is null && Commands > 0;

    private int Count(string status) => Result.Tables.Sum(t => t.IndexOf("command") >= 0 && t.IndexOf("status") is >= 0 and var i ? t.Rows.Count(r => r[i] == status) : 0);
}

/// <summary>승인해서 시작한 실행. 브라우저를 닫아도 계속되며, 다시 들어오면 이어서 볼 수 있다.</summary>
public sealed class MaintenanceRun(MaintenancePlan plan)
{
    private readonly ConcurrentQueue<string> _messages = new();

    public Guid Id { get; } = Guid.NewGuid();
    public string Server => plan.Server;
    public string Procedure => plan.Info.Name;
    public IReadOnlyDictionary<string, string> Values => plan.Values;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    public ExecutionResult? Result { get; private set; }
    public bool IsRunning => Result is null;
    public IReadOnlyCollection<string> Messages => _messages;

    internal void Add(string message) => _messages.Enqueue(message);

    internal void Complete(ExecutionResult result) => Result = result;
}

/// <summary>
/// 유지보수 프로시저를 계획(실행 인자 = 0) → 승인 → 실행(실행 인자 = 1) 순서로만 부른다.
/// 실행은 승인한 계획의 인자를 그대로 쓰며, 화면이 인자를 다시 보내지 않는다. 계획은 한 번만, 10분 안에만 쓸 수 있다.
/// </summary>
public sealed class MaintenanceRunner(DbaServers servers, ProcedureCatalog catalog, ILogger<MaintenanceRunner> logger, TimeProvider? time = null)
{
    public static readonly TimeSpan PlanLifetime = TimeSpan.FromMinutes(10);
    private const int KeepRuns = 20;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, MaintenancePlan> _plans = new();
    private readonly List<MaintenanceRun> _runs = [];
    private readonly Lock _gate = new();

    /// <summary>최근 실행 (새 것부터).</summary>
    public IReadOnlyList<MaintenanceRun> Runs
    {
        get { lock (_gate) return [.. _runs.AsEnumerable().Reverse()]; }
    }

    public async Task<(MaintenancePlan? Plan, string? Error)> PlanAsync(
        DbaServer server, string procedure, IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken = default)
    {
        var (info, error) = await catalog.GetAsync(server, procedure, cancellationToken).ConfigureAwait(false);
        if (info is null) return (null, error);
        if (info.Kind != ProcedureKind.Maintenance) return (null, $"유지보수 프로시저가 아닙니다: {info.Name}");
        // 프로시저에 있는 인자만 넘긴다. 실행 인자는 목록에서 빠져 있으므로 화면에서 끼워 넣을 수 없다
        if (values.Keys.FirstOrDefault(k => !info.Parameters.Any(p => string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase))) is { } unknown)
            return (null, $"없는 인자입니다: {unknown}");

        var copy = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        var result = await ExecuteAsync(server, info, copy, execute: false, null, null, cancellationToken).ConfigureAwait(false);
        var plan = new MaintenancePlan(Guid.NewGuid(), server.Name, info, copy, result, _time.GetUtcNow());
        foreach (var old in _plans.Values.Where(IsExpired)) _plans.TryRemove(old.Id, out _);
        if (plan.CanApprove) _plans[plan.Id] = plan;
        return (plan, null);
    }

    /// <summary>계획을 승인해 실행을 시작한다. 끝나기를 기다리지 않는다.</summary>
    public (MaintenanceRun? Run, string? Error) Approve(Guid planId)
    {
        MaintenanceRun run;
        ProcedureInfo info;
        DbaServer server;
        lock (_gate)
        {
            if (!_plans.TryGetValue(planId, out var plan) || IsExpired(plan)) return (null, "계획이 없거나 만들어진 지 10분이 지났습니다. 계획을 다시 만드세요.");
            if (servers.Find(plan.Server) is not { } found) return (null, $"서버 설정이 없습니다: {plan.Server}");
            if (!found.AllowExecute) return (null, $"{found.Name} 은 계획만 볼 수 있게 설정되어 있습니다 (Neo:Dba:Servers 의 AllowExecute).");
            if (_runs.Any(r => r.IsRunning && r.Server == plan.Server)) return (null, $"{plan.Server} 에서 다른 작업이 실행 중입니다. 끝난 뒤 다시 하세요.");

            _plans.TryRemove(planId, out _);
            server = found;
            info = plan.Info;
            run = new MaintenanceRun(plan);
            _runs.Add(run);
            if (_runs.Count > KeepRuns) _runs.Remove(_runs.First(r => !r.IsRunning));
        }

        logger.LogInformation("유지보수 실행 시작: {Server} {Procedure} {Values}", run.Server, run.Procedure, run.Values);
        _ = Task.Run(async () =>
        {
            ExecutionResult result;
            try
            {
                result = await ExecuteAsync(server, info, run.Values, execute: true, 0, run.Add, CancellationToken.None).ConfigureAwait(false);
                if (result.Error is null && Failed(result) is > 0 and var failed) result = result with { Error = $"{failed}건이 실패했습니다. 결과의 error_message 를 확인하세요." };
            }
            catch (Exception e)
            {
                logger.LogError(e, "유지보수 실행 오류: {Server} {Procedure}", run.Server, run.Procedure);
                result = new ExecutionResult([], [], e.Message, DateTimeOffset.Now - run.StartedAt);
            }

            run.Complete(result);
            logger.LogInformation("유지보수 실행 끝: {Server} {Procedure} {Outcome} {Elapsed}", run.Server, run.Procedure, result.Error ?? "성공", result.Elapsed);
        });
        return (run, null);
    }

    // PostgreSQL 은 일부가 실패해도 오류를 던지지 않는다 (던지면 성공한 작업과 기록까지 되돌려진다)
    private static int Failed(ExecutionResult result) => result.Tables.Sum(t => t.IndexOf("status") is >= 0 and var i ? t.Rows.Count(r => r[i] == "FAILED") : 0);

    private bool IsExpired(MaintenancePlan plan) => _time.GetUtcNow() - plan.CreatedAt > PlanLifetime;

    private Task<ExecutionResult> ExecuteAsync(DbaServer server, ProcedureInfo procedure, IReadOnlyDictionary<string, string> values, bool execute, int? timeout, Action<string>? onMessage, CancellationToken cancellationToken)
        => servers.CallAsync(server, procedure, [.. values, new(DbaDialect.Of(server).ExecuteParameter, execute ? "1" : "0")], timeout, onMessage, cancellationToken);
}
