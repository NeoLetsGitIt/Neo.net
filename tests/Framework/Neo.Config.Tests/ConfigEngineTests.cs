using Microsoft.Extensions.DependencyInjection;
using Neo.Data.Procedures;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;

namespace Neo.Config.Tests;

// 생성 결과 전체(schema/ → migrations/ → programmable/ 의 생성 CRUD · 손으로 쓴 프로시저 → 기술자 → dialect → 엔드포인트)를
// 실제 PostgreSQL · MySQL · MariaDB 로 검증한다. SQL Server 와 같은 시나리오 (ConfigScenarios).
// 실행: database/scripts/verify.ps1 -Engine <엔진> -Test  (연결 문자열을 환경 변수로 넣어 준다 — 비밀번호를 화면 · 명령줄에 남기지 않는다)

public sealed class ConfigPostgreSqlTests
{
    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task Crud_and_values_through_the_endpoints()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        await using var app = await ConfigTestHost.StartAsync(services =>
        {
            services.AddNeoPostgreSqlConnection(db.ConnectionString, "CommonDB");
            services.AddNeoConfig("CommonDB");
            services.SetNeoSchemaVersionMode(SchemaVersionMode.Fail);   // 버전 프로시저까지 배포했다 — 다르면 시작하지 않는다
        });
        await ConfigScenarios.CrudAsync(app.Client());
        await ConfigScenarios.ConcurrencyAsync(app.Client());
        await ConfigScenarios.ValuesAsync(app);
        await ConfigScenarios.SecretsAsync(app);
    }

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task Worker_reads_settings_through_IConfiguration()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        await ConfigWorkerScenario.RunAsync(services => services.AddNeoPostgreSqlConnection(db.ConnectionString, "CommonDB"));
    }

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task Common_procedures_run()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        await CommonProcedureScenario.PostgreSqlAsync(db.ConnectionString);
    }

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task Security_audits_and_grants_least_privilege()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        await CommonProcedureScenario.PostgreSqlSecurityAsync(db.ConnectionString);
    }

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task Health_check_finds_problems()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        await CommonProcedureScenario.PostgreSqlMonitoringAsync(db.ConnectionString);
    }
}

public sealed class ConfigMySqlTests
{
    [IntegrationFact(EngineTestDatabase.MySqlVariable)]
    public async Task Crud_and_values_through_the_endpoints()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MySqlVariable, "CommonDB.MySql");
        await using var app = await ConfigTestHost.StartAsync(services =>
        {
            services.AddNeoMySqlConnection(db.ConnectionString, "CommonDB");
            services.AddNeoConfig("CommonDB");
            services.SetNeoSchemaVersionMode(SchemaVersionMode.Fail);   // 버전 프로시저까지 배포했다 — 다르면 시작하지 않는다
        });
        await ConfigScenarios.CrudAsync(app.Client());
        await ConfigScenarios.ConcurrencyAsync(app.Client());
        await ConfigScenarios.ValuesAsync(app);
        await ConfigScenarios.SecretsAsync(app);
    }

    [IntegrationFact(EngineTestDatabase.MySqlVariable)]
    public async Task Worker_reads_settings_through_IConfiguration()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MySqlVariable, "CommonDB.MySql");
        await ConfigWorkerScenario.RunAsync(services => services.AddNeoMySqlConnection(db.ConnectionString, "CommonDB"));
    }

    [IntegrationFact(EngineTestDatabase.MySqlVariable)]
    public async Task Common_procedures_run()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MySqlVariable, "CommonDB.MySql");
        await CommonProcedureScenario.MySqlAsync(db.ConnectionString);
    }

    [IntegrationFact(EngineTestDatabase.MySqlVariable)]
    public async Task Health_check_finds_problems()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MySqlVariable, "CommonDB.MySql");
        await CommonProcedureScenario.MySqlMonitoringAsync(db.ConnectionString);
    }

    [IntegrationFact(EngineTestDatabase.MySqlVariable)]
    public async Task Security_audits_and_grants_least_privilege()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MySqlVariable, "CommonDB.MySql");
        await CommonProcedureScenario.MySqlSecurityAsync(db.ConnectionString);
    }
}

public sealed class ConfigMariaDbTests
{
    [IntegrationFact(EngineTestDatabase.MariaDbVariable)]
    public async Task Crud_and_values_through_the_endpoints()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MariaDbVariable, "CommonDB.MariaDB");
        await using var app = await ConfigTestHost.StartAsync(services =>
        {
            services.AddNeoMariaDbConnection(db.ConnectionString, "CommonDB");
            services.AddNeoConfig("CommonDB");
            services.SetNeoSchemaVersionMode(SchemaVersionMode.Fail);   // 버전 프로시저까지 배포했다 — 다르면 시작하지 않는다
        });
        await ConfigScenarios.CrudAsync(app.Client());
        await ConfigScenarios.ConcurrencyAsync(app.Client());
        await ConfigScenarios.ValuesAsync(app);
        await ConfigScenarios.SecretsAsync(app);
    }

    [IntegrationFact(EngineTestDatabase.MariaDbVariable)]
    public async Task Worker_reads_settings_through_IConfiguration()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MariaDbVariable, "CommonDB.MariaDB");
        await ConfigWorkerScenario.RunAsync(services => services.AddNeoMariaDbConnection(db.ConnectionString, "CommonDB"));
    }

    [IntegrationFact(EngineTestDatabase.MariaDbVariable)]
    public async Task Common_procedures_run()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MariaDbVariable, "CommonDB.MariaDB");
        await CommonProcedureScenario.MySqlAsync(db.ConnectionString);
    }

    [IntegrationFact(EngineTestDatabase.MariaDbVariable)]
    public async Task Health_check_finds_problems()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MariaDbVariable, "CommonDB.MariaDB");
        await CommonProcedureScenario.MySqlMonitoringAsync(db.ConnectionString, mariaDb: true);
    }

    [IntegrationFact(EngineTestDatabase.MariaDbVariable)]
    public async Task Security_audits_and_grants_least_privilege()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.MariaDbVariable, "CommonDB.MariaDB");
        await CommonProcedureScenario.MySqlSecurityAsync(db.ConnectionString, mariaDb: true);
    }
}
