namespace Neo.Config.Tests;

/// <summary>CommonDB.SQLServer 프로젝트 전체를 임시 DB 에 만들고 운영용 SP 를 부른다 (다른 엔진의 Common_procedures_run 과 같은 시나리오).</summary>
[Collection(ConfigTestDatabase.Collection)]
public sealed class CommonSqlServerTests
{
    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Common_procedures_run()
    {
        await using var db = await ConfigTestDatabase.CreateCommonAsync(project: true);
        await using var copy = await ConfigTestDatabase.CreateCommonAsync(project: false);
        await CommonProcedureScenario.SqlServerAsync(db.ConnectionString, copy.Name);
    }

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Common_procedures_report_failures()
    {
        await using var db = await ConfigTestDatabase.CreateCommonAsync(project: true);
        await CommonProcedureScenario.SqlServerFailuresAsync(db.ConnectionString);
    }

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Common_monitoring_collects_compares_and_notifies()
    {
        await using var db = await ConfigTestDatabase.CreateCommonAsync(project: true);
        await CommonProcedureScenario.SqlServerMonitoringAsync(db.ConnectionString);
    }

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Common_restore_follows_backup_chain()
    {
        await using var db = await ConfigTestDatabase.CreateCommonAsync(project: true);
        await CommonProcedureScenario.SqlServerRestoreAsync(db.ConnectionString);
    }

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Common_security_audits_and_grants_least_privilege()
    {
        await using var db = await ConfigTestDatabase.CreateCommonAsync(project: true);
        await CommonProcedureScenario.SqlServerSecurityAsync(db.ConnectionString);
    }
}
