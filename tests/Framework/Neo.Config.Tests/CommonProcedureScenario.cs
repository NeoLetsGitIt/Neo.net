using System.Data.Common;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;

namespace Neo.Config.Tests;

/// <summary>
/// CommonDB 의 System · Maintenance · Performance · Transfer · Model 프로시저를 실제 서버에서 한 번씩 부른다.
/// 유지 관리는 명령만 만들게 하고(실행하지 않음), 이전은 내보내기 → 정리 → 가져오기 왕복, 모델은 자기 자신과의 비교까지 본다.
/// </summary>
internal static class CommonProcedureScenario
{
    private const string RuleXml =
        """
        <RULES>
          <INSERT-BY-KEY><TABLE name="t_character" key="id" owner="account_id" replace="guild_id:0" /></INSERT-BY-KEY>
          <INSERT-BY-REFERRING><TABLE name="t_item" key="char_id" reffer="t_character" /></INSERT-BY-REFERRING>
          <MERGE><TABLE name="t_wallet" key="account_id" merge="gold:SUM" init="gold:0" /></MERGE>
        </RULES>
        """;

    private const string Tables =
        """
        CREATE TABLE t_character (id bigint PRIMARY KEY, account_id bigint NOT NULL, nickname varchar(50) NOT NULL, guild_id int);
        CREATE TABLE t_item (id bigint PRIMARY KEY, char_id bigint NOT NULL, price numeric(20,4), FOREIGN KEY (char_id) REFERENCES t_character (id));
        CREATE TABLE t_wallet (account_id bigint PRIMARY KEY, gold int);
        INSERT INTO t_character VALUES (1, 10, '한글"이름', 7), (2, 20, 'other', 8);
        INSERT INTO t_item VALUES (100, 1, 12345678901234.5678), (200, 2, 1);
        INSERT INTO t_wallet VALUES (10, 100), (20, 5);
        """;

    /// <summary>스키마 비교가 표 밖의 개체(뷰 · 외래 키 · CHECK …)도 보는지 확인하려고 만들고, 나중에 바꾸는 것.</summary>
    private const string ModelTable =
        """
        CREATE TABLE it_model (id bigint PRIMARY KEY, char_id bigint NOT NULL, grade int NOT NULL,
          CONSTRAINT it_model_fk FOREIGN KEY (char_id) REFERENCES t_character (id), CONSTRAINT it_model_ck CHECK (grade > 0));
        CREATE UNIQUE INDEX it_index ON it_model (grade);
        """;

    private const string ModelView = "CREATE VIEW it_view AS SELECT id FROM it_model";

    public static async Task PostgreSqlAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await RunAsync(connection, Tables);

        // System
        Assert.NotNull(await ScalarAsync(connection, "SELECT usp_log_error_handle('23505', 'dup', 'test')"));
        Assert.Equal(1L, await ScalarAsync(connection, "SELECT count(*) FROM log_error"));
        Assert.True((long)(await ScalarAsync(connection, "SELECT count(*) FROM log_database WHERE event = 'CREATE TABLE'"))! >= 3);

        // Maintenance (명령만)
        foreach (var call in new[]
        {
            "usp_maint_database_list()", "usp_maint_backup(p_directory => '/backup')", "usp_maint_cleanup_history()", "usp_maint_database_option()",
            "usp_maint_index(p_min_page_count => 1)", "usp_maint_integrity_check()", "usp_maint_log_file()", "usp_maint_query_store()", "usp_maint_statistics()",
        })
        {
            await RunAsync(connection, $"SELECT * FROM {call}");
        }
        Assert.Equal(0L, await ScalarAsync(connection, "SELECT count(*) FROM log_maintenance"));

        // Performance
        foreach (var name in PerformanceNames)
        {
            var sample = name is "waits" or "snapshot_delta" ? ", p_sample_seconds => 1" : "";
            var rows = await RunAsync(connection, $"SELECT section, title, data ->> 'error' AS error FROM usp_perf_{name}(p_section => 'ALL'{sample})");
            Assert.NotEmpty(rows[0]);
        }

        // Transfer
        await RunAsync(connection, $"SELECT * FROM usp_transfer_import_rule('R', '{RuleXml}')");
        Assert.Equal("BUILT", await ScalarAsync(connection, "SELECT status FROM usp_transfer_build_meta_data('R', p_check_unlisted => false)"));
        await RunAsync(connection, "SELECT * FROM usp_transfer_export('R', 10, '[1]', p_transfer_no => 1)");
        await RunAsync(connection, "SELECT * FROM usp_transfer_clean('R', 10, '[1]')");
        Assert.Equal(1L, await ScalarAsync(connection, "SELECT count(*) FROM t_character"));
        await RunAsync(connection, "SELECT * FROM usp_transfer_import('R', 1, p_new_owner_key => 20)");
        await AssertTransferredAsync(connection);

        // Model
        await RunAsync(connection, ModelTable + ModelView + "; CREATE DOMAIN it_code AS varchar(10); CREATE TYPE it_rows AS (id int, name varchar(20)); CREATE SEQUENCE it_seq; CREATE FUNCTION it_ddl() RETURNS event_trigger LANGUAGE plpgsql AS 'BEGIN END'; CREATE EVENT TRIGGER it_ddl ON ddl_command_end EXECUTE FUNCTION it_ddl()");
        Assert.Equal(0m, await ScalarAsync(connection, "SELECT sum(mismatch_count) FROM usp_check_schema_equality_between_json_and_catalog(usp_get_schema_from_db())"));
        Assert.Equal(3L, await ScalarAsync(connection, "SELECT count(*) FROM usp_create_full_script_from_json(usp_get_schema_from_db()) WHERE object_type = 'TABLE' AND object_name LIKE 'public.t\\_%'"));
        await RunAsync(connection, "SELECT set_config('it.spec', usp_get_schema_from_db()::text, false)");
        await RunAsync(connection,
            """
            CREATE SCHEMA it_extra;
            ALTER DOMAIN it_code SET NOT NULL;
            CREATE OR REPLACE VIEW it_view AS SELECT id FROM it_model WHERE grade > 1;
            ALTER TABLE it_model DROP CONSTRAINT it_model_fk;
            ALTER TABLE it_model ADD CONSTRAINT it_model_fk FOREIGN KEY (char_id) REFERENCES t_character (id) ON DELETE CASCADE;
            ALTER TABLE it_model DROP CONSTRAINT it_model_ck;
            ALTER EVENT TRIGGER it_ddl DISABLE;
            DROP INDEX it_index;
            CREATE INDEX it_index ON it_model (grade);
            ALTER TYPE it_rows ALTER ATTRIBUTE name TYPE varchar(30);
            ALTER SEQUENCE it_seq INCREMENT BY 10;
            """);
        var changed = await RunAsync(connection, "SELECT c.object_type, c.object_name, c.difference FROM generate_series(1, 17) AS n CROSS JOIN LATERAL usp_compare_schema_object(current_setting('it.spec')::json, usp_get_schema_from_db(), n) AS c");
        Assert.Equal(["ALIAS_TYPE", "CHECK_CONSTRAINT", "DATABASE_TRIGGER", "FOREIGN_KEY", "INDEX", "SCHEMA", "SEQUENCE", "TYPE_COLUMN", "VIEW"], ChangedTypes(changed[0]));
    }

    /// <summary>상태 점검이 문제를 찾아 저장하고, 항목 하나를 볼 수 없어도 나머지를 계속하는지.</summary>
    public static async Task PostgreSqlMonitoringAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var slot = $"neo_it_{Guid.NewGuid():N}";
        async Task<Dictionary<string, short>> CollectAsync()
        {
            var rows = (await RunAsync(connection, "SELECT * FROM usp_mon_collect_health(p_slot_retained_gb => 0.001)"))[0];
            Assert.DoesNotContain(rows, r => ((string)r["verdict"]!).Contains("점검하지 못함", StringComparison.Ordinal) && (string)r["check_code"]! != "JOB");
            return rows.GroupBy(r => (string)r["check_code"]!).ToDictionary(g => g.Key, g => g.Max(r => (short)r["severity"]!));
        }

        var clean = await CollectAsync();
        Assert.Superset(new HashSet<string> { "DB_STATE", "XID", "BACKUP_LOG", "SUSPECT_PAGE", "CONNECTION" }, clean.Keys.ToHashSet());
        Assert.DoesNotContain("SEQUENCE", clean.Keys);
        Assert.DoesNotContain("MAINT", clean.Keys);
        Assert.DoesNotContain("JOB", clean.Keys);

        // pg_cron 은 시험 서버에 없어 같은 모양의 표로 대신한다
        await RunAsync(connection,
            """
            CREATE SEQUENCE it_seq MAXVALUE 10; SELECT setval('it_seq', 9);
            INSERT INTO log_maintenance (run_id, procedure_name, database_name, action, command, status, error_message) VALUES (gen_random_uuid(), 'it', current_database(), 'X', 'x', 'FAILED', 'boom');
            CREATE SCHEMA cron;
            CREATE TABLE cron.job (jobid bigint, command text, active boolean);
            CREATE TABLE cron.job_run_details (jobid bigint, runid bigint, status text, return_message text);
            INSERT INTO cron.job VALUES (1, 'SELECT 1', true), (2, 'SELECT 2', false);
            INSERT INTO cron.job_run_details VALUES (1, 1, 'succeeded', ''), (1, 2, 'failed', 'boom'), (2, 1, 'failed', 'off');
            """);
        await RunAsync(connection, $"SELECT pg_create_physical_replication_slot('{slot}', true)");
        try
        {
            await RunAsync(connection, "CREATE TABLE it_wal AS SELECT repeat('x', 1000) AS t FROM generate_series(1, 5000)");
            var found = await CollectAsync();
            Assert.Equal(2, found["SEQUENCE"]);
            Assert.Equal(2, found["MAINT"]);
            Assert.Equal(2, found["JOB"]);
            Assert.Equal(1, found["REPL_SLOT"]);
        }
        finally
        {
            await RunAsync(connection, $"SELECT pg_drop_replication_slot('{slot}')");
        }

        // 백업: 기록이 없으면 주의, 만들어 준 명령이 남긴 기록이 있으면 정상, 오래되면 위험. 복원 시험은 백업한 DB 만 본다
        async Task<Dictionary<string, string>> BackupAsync() => (await RunAsync(connection, "SELECT check_code, severity FROM usp_mon_collect_health() WHERE target_name = current_database() AND check_code IN ('BACKUP_FULL', 'RESTORE_TEST')"))[0]
            .ToDictionary(r => (string)r["check_code"]!, r => $"{r["severity"]}");
        Assert.Equal(new() { ["BACKUP_FULL"] = "1" }, await BackupAsync());
        Assert.Equal("SKIPPED", await ScalarAsync(connection, "SELECT status FROM usp_maint_restore_test(current_database())"));
        var backup = (string)(await ScalarAsync(connection, "SELECT command FROM usp_maint_backup(p_directory => '/backup') WHERE action = 'BACKUP_FULL'"))!;
        Assert.Contains(" && psql ", backup);
        await RunAsync(connection, backup.Split(" -c \"")[1].TrimEnd('"'));
        Assert.Equal(new() { ["BACKUP_FULL"] = "0", ["RESTORE_TEST"] = "1" }, await BackupAsync());
        var restore = (await RunAsync(connection, "SELECT * FROM usp_maint_restore_test(current_database(), p_execute => true)"))[0];
        Assert.Equal(["CREATE_DATABASE:MANUAL", "RESTORE_TEST:MANUAL", "DROP_DATABASE:MANUAL"], restore.Select(r => $"{r["action"]}:{r["status"]}"));
        await RunAsync(connection, ((string)restore[1]["command"]!).Split(" -c \"")[1].TrimEnd('"'));
        Assert.Equal(new() { ["BACKUP_FULL"] = "0", ["RESTORE_TEST"] = "0" }, await BackupAsync());
        await RunAsync(connection, "UPDATE log_maintenance SET end_time = end_time - interval '100 days' WHERE action IN ('BACKUP_FULL', 'RESTORE_TEST')");
        Assert.Equal(new() { ["BACKUP_FULL"] = "2", ["RESTORE_TEST"] = "1" }, await BackupAsync());
        await Assert.ThrowsAsync<PostgresException>(() => RunAsync(connection, "SELECT * FROM usp_maint_restore('/a.dump', current_database())"));   // 덮어쓰지 않는다
        await Assert.ThrowsAsync<PostgresException>(() => RunAsync(connection, "SELECT * FROM usp_maint_restore('/a.dump\" & calc', 'x')"));

        // 볼 수 없는 항목은 주의로 남기고 나머지는 저장한다
        await RunAsync(connection, "ALTER TABLE cron.job_run_details RENAME COLUMN status TO state");
        Assert.Equal(1, (await CollectAsync())["JOB"]);
        Assert.Equal("CF002", (await Assert.ThrowsAsync<PostgresException>(() => RunAsync(connection, "SELECT * FROM usp_mon_collect_health(p_connection_warn_pct => 99)"))).SqlState);
    }

    /// <summary>권한: 심어 둔 문제를 점검이 찾고, READER 는 진단을 돌리되 데이터와 기록 변경은 막히며, OPERATOR 는 점검을 저장할 수 있다.</summary>
    public static async Task PostgreSqlSecurityAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var tag = connection.Database![^8..];
        var (reader, oper, weak, strong) = ($"it_r_{tag}", $"it_o_{tag}", $"it_w_{tag}", $"it_s_{tag}");
        var password = $"It!{Guid.NewGuid():N}";
        var roles = await ScalarAsync(connection, "SELECT to_regrole('dba_reader')::text") is string;
        NpgsqlConnection As(string role) => new(new NpgsqlConnectionStringBuilder(connectionString) { Username = role, Password = password, Pooling = false }.ConnectionString);
        try
        {
            await RunAsync(connection, $"""
                CREATE ROLE {reader} LOGIN PASSWORD '{password}'; CREATE ROLE {oper} LOGIN PASSWORD '{password}'; CREATE ROLE {strong} LOGIN PASSWORD '{password}' BYPASSRLS;
                CREATE ROLE {weak} LOGIN PASSWORD '{weak}'; GRANT pg_execute_server_program TO {weak};
                CREATE TABLE it_secret (id int); GRANT SELECT ON it_secret TO PUBLIC;
                CREATE FUNCTION it_definer() RETURNS int LANGUAGE sql SECURITY DEFINER AS 'SELECT 1';
                """);
            var audit = (await RunAsync(connection, "SELECT * FROM usp_sec_audit(1)"))[0];
            string[] Found(string code) => [.. audit.Where(r => (string)r["check_code"]! == code).Select(r => $"{r["principal_name"]}:{r["severity"]}")];
            Assert.Contains($"{weak}:2", Found("LOGIN_PWD"));
            Assert.DoesNotContain(Found("LOGIN_PWD"), f => f.StartsWith(strong, StringComparison.Ordinal));
            Assert.Contains($"{weak}:2", Found("ROLE_MEMBER"));
            Assert.Contains($"{strong}:1", Found("ROLE_ATTR"));
            Assert.Equal(["PUBLIC:1"], Found("PUBLIC_PERM"));
            Assert.Single(Found("SECDEF"));
            Assert.All(audit, r => Assert.False(string.IsNullOrWhiteSpace((string?)r["verdict"])));
            await RunAsync(connection, "REVOKE SELECT ON it_secret FROM PUBLIC");

            // 기본은 계획만. 두 번 실행해도 같다
            await RunAsync(connection, $"SELECT * FROM usp_sec_grant_access('{reader}')");
            Assert.Equal(false, await ScalarAsync(connection, $"SELECT pg_has_role('{reader}', 'pg_monitor', 'MEMBER')"));
            for (var i = 0; i < 2; i++)
            {
                var granted = await RunAsync(connection, $"SELECT * FROM usp_sec_grant_access('{reader}', p_execute => true) UNION ALL SELECT * FROM usp_sec_grant_access('{oper}', 'OPERATOR', true)");
                Assert.All(granted[0], r => Assert.True((string)r["status"]! is "SUCCESS" or "SKIPPED", $"{r["command"]}: {r["error_message"]}"));
            }

            await using (var login = As(reader))
            {
                await login.OpenAsync();
                foreach (var name in PerformanceNames.Where(n => n is not ("waits" or "snapshot_delta")))
                    await RunAsync(login, $"SELECT * FROM usp_perf_{name}()");
                await RunAsync(login, "SELECT * FROM log_health_check");
                Assert.Equal(1L, await ScalarAsync(login, "SELECT count(*) FROM usp_sec_audit() WHERE check_code = 'INCOMPLETE'"));
                foreach (var denied in new[] { "SELECT * FROM it_secret", "DELETE FROM log_maintenance", "SELECT * FROM usp_mon_collect_health()" })
                    Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => RunAsync(login, denied))).SqlState);
            }

            await using (var login = As(oper))
            {
                await login.OpenAsync();
                Assert.DoesNotContain((await RunAsync(login, "SELECT * FROM usp_mon_collect_health()"))[0], r => ((string)r["verdict"]!).Contains("점검하지 못함", StringComparison.Ordinal));
                Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => RunAsync(login, "SELECT * FROM it_secret"))).SqlState);
                Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => RunAsync(login, "DELETE FROM log_maintenance"))).SqlState);
            }
        }
        finally
        {
            await RunAsync(connection, "DROP FUNCTION IF EXISTS it_definer()");
            foreach (var role in new[] { reader, oper, weak, strong }) await RunAsync(connection, $"DROP ROLE IF EXISTS {role}");
            if (!roles)
            {
                foreach (var role in new[] { "dba_operator", "dba_reader" })
                    if (await ScalarAsync(connection, $"SELECT to_regrole('{role}')::text") is string) await RunAsync(connection, $"DROP OWNED BY {role}; DROP ROLE {role}");
            }
        }
    }

    /// <summary>상태 점검이 문제를 찾아 저장하고, 권한이 모자라 못 보는 항목이 있어도 나머지를 계속하는지.</summary>
    public static async Task MySqlMonitoringAsync(string connectionString, bool mariaDb = false)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        async Task<Dictionary<string, int>> CollectAsync()
        {
            var rows = (await RunAsync(connection, "CALL usp_mon_collect_health(NULL, NULL, 1, NULL, NULL, NULL)"))[0];
            Assert.DoesNotContain(rows, r => ((string)r["verdict"]!).Contains("점검하지 못함", StringComparison.Ordinal));
            // 다른 시험의 DB 도 같은 서버에 있다. 이 DB 와 서버 전체의 것만 본다
            return rows.Where(r => (string)r["target_name"]! is var t && (t == "(서버 전체)" || t.Contains(connection.Database, StringComparison.Ordinal)))
                .GroupBy(r => (string)r["check_code"]!).ToDictionary(g => g.Key, g => g.Max(r => Convert.ToInt32(r["severity"])));
        }

        var clean = await CollectAsync();
        string[] always = ["BACKUP_FULL", "BACKUP_LOG", "CONNECTION", "DB_STATE", "PURGE"];
        Assert.Equal(mariaDb ? always : [.. always, "SUSPECT_PAGE"], clean.Keys.Order());   // MariaDB 는 오류 로그를 SQL 로 볼 수 없다
        Assert.Equal(0, clean["DB_STATE"]);

        await RunAsync(connection,
            """
            CREATE TABLE it_myisam (id INT) ENGINE = MyISAM;
            CREATE TABLE it_inc (id TINYINT AUTO_INCREMENT PRIMARY KEY);
            INSERT INTO it_inc VALUES (120);
            INSERT INTO log_maintenance (run_id, procedure_name, database_name, `action`, command, `status`, error_message, login_name) VALUES (UUID(), 'it', DATABASE(), 'X', 'x', 'FAILED', 'boom', 'it');
            CREATE EVENT it_event ON SCHEDULE EVERY 1 SECOND DO INSERT INTO it_nope VALUES (1);
            """);
        await using var other = new MySqlConnection(connectionString);
        await other.OpenAsync();
        await RunAsync(other, "START TRANSACTION; INSERT INTO it_inc VALUES (1)");
        await RunAsync(connection, "DO SLEEP(3)");   // 이벤트가 돌 시간
        await RunAsync(connection, "SET SESSION timestamp = UNIX_TIMESTAMP() + 90");   // 가장 짧은 기준이 1분이라 이 연결의 시계만 앞으로 돌린다
        var found = await CollectAsync();
        await RunAsync(connection, "SET SESSION timestamp = DEFAULT");
        await RunAsync(connection, "DROP EVENT it_event");
        await RunAsync(other, "ROLLBACK");
        Assert.Equal(1, found["DB_STATE"]);
        Assert.Equal(1, found["LONG_XACT"]);
        Assert.Equal(2, found["AUTO_INC"]);
        Assert.Equal(mariaDb ? (string?)await ScalarAsync(connection, "SELECT @@global.event_scheduler") == "ON" ? 0 : 1 : 2, found["JOB"]);
        Assert.Equal(2, found["MAINT"]);
        Assert.Equal(2L, await ScalarAsync(connection, "SELECT COUNT(DISTINCT run_id) FROM log_health_check"));
        if (!mariaDb) Assert.Equal(86400L, Convert.ToInt64(await ScalarAsync(connection, "SELECT @@session.information_schema_stats_expiry")));

        // 백업: 기록이 없으면 주의, 만들어 준 명령이 남긴 기록이 있으면 정상, 오래되면 위험. 복원 시험은 백업한 DB 만 본다
        var name = connection.Database;
        async Task<Dictionary<string, string>> BackupAsync() => (await RunAsync(connection, "CALL usp_mon_collect_health(NULL, NULL, NULL, NULL, NULL, NULL)"))[0]
            .Where(r => (string)r["target_name"]! == name && (string)r["check_code"]! is ("BACKUP_FULL" or "RESTORE_TEST")).ToDictionary(r => (string)r["check_code"]!, r => $"{r["severity"]}");
        static string Record(object? command) => ((string)command!).Split(" -e \"")[1].TrimEnd('"');
        Assert.Equal(new() { ["BACKUP_FULL"] = "1" }, await BackupAsync());
        Assert.Equal("SKIPPED", (await RunAsync(connection, "CALL usp_maint_restore_test(DATABASE(), FALSE)"))[0].Single()["status"]);
        var backup = (await RunAsync(connection, $"CALL {await MySqlCallAsync(connection, "usp_maint_backup", ("p_directory", "'C:\\\\backup\\\\'"))}"))[0].Single(r => (string)r["action"]! == "BACKUP_FULL");
        Assert.DoesNotContain("--databases", (string)backup["command"]!);   // 있으면 다른 이름으로 복원할 때 원본에 쓴다
        Assert.StartsWith($"C:/backup/{name}/", (string)backup["object_name"]!);
        await RunAsync(connection, Record(backup["command"]));
        Assert.Equal(new() { ["BACKUP_FULL"] = "0", ["RESTORE_TEST"] = "1" }, await BackupAsync());
        var restore = (await RunAsync(connection, "CALL usp_maint_restore_test(DATABASE(), TRUE)"))[0];
        Assert.Equal(["CREATE_DATABASE:MANUAL", "RESTORE_TEST:MANUAL", "DROP_DATABASE:MANUAL"], restore.Select(r => $"{r["action"]}:{r["status"]}"));
        // 복원한 DB 가 없으면(개체 수가 다르면) 기록하지 않는다
        await Assert.ThrowsAsync<MySqlException>(() => RunAsync(connection, Record(restore[1]["command"])));
        await RunAsync(connection, "UPDATE log_maintenance SET detail = ufn_maint_object_count('it_nope') WHERE `action` = 'BACKUP_FULL'");
        await RunAsync(connection, Record(restore[1]["command"]));
        Assert.Equal(new() { ["BACKUP_FULL"] = "0", ["RESTORE_TEST"] = "0" }, await BackupAsync());
        await RunAsync(connection, "UPDATE log_maintenance SET end_time = end_time - INTERVAL 100 DAY WHERE `action` IN ('BACKUP_FULL', 'RESTORE_TEST')");
        Assert.Equal(new() { ["BACKUP_FULL"] = "2", ["RESTORE_TEST"] = "1" }, await BackupAsync());
        await Assert.ThrowsAsync<MySqlException>(() => RunAsync(connection, "CALL usp_maint_restore('/a.sql', DATABASE(), NULL)"));   // 덮어쓰지 않는다
        await Assert.ThrowsAsync<MySqlException>(() => RunAsync(connection, "CALL usp_maint_restore('/a.sql\" & calc', 'x', NULL)"));

        // 항목 하나를 못 봐도 계속한다
        await RunAsync(connection, "RENAME TABLE log_maintenance TO it_hidden");
        var partial = (await RunAsync(connection, "CALL usp_mon_collect_health(NULL, NULL, NULL, NULL, NULL, NULL)"))[0];
        Assert.Equal(["BACKUP_FULL", "MAINT", "RESTORE_TEST"], partial.Where(r => (string)r["target_name"]! == "(점검 실패)").Select(r => (string)r["check_code"]!).Order());
        Assert.Contains(partial, r => (string)r["check_code"]! == "CONNECTION");

        var error = await Assert.ThrowsAsync<MySqlException>(() => RunAsync(connection, "CALL usp_mon_collect_health(95, 80, NULL, NULL, NULL, NULL)"));
        Assert.Equal("CF002", error.SqlState);
    }

    /// <summary>권한 점검이 약한 계정을 찾고, 역할을 받은 계정이 필요한 것만 할 수 있는지.</summary>
    public static async Task MySqlSecurityAsync(string connectionString, bool mariaDb = false)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        var db = connection.Database;
        var tag = db[^8..];
        var (reader, oper, weak, old) = ($"it_r_{tag}", $"it_o_{tag}", $"it_w_{tag}", $"it_n_{tag}");
        var password = $"It!{Guid.NewGuid():N}";
        var roles = (long)(await ScalarAsync(connection, "SELECT COUNT(*) FROM mysql.user WHERE User = 'dba_reader'"))! > 0;
        MySqlConnection As(string user) => new(new MySqlConnectionStringBuilder(connectionString) { UserID = user, Password = password, Pooling = false }.ConnectionString);
        async Task DeniedAsync(MySqlConnection login, params string[] statements)
        {
            foreach (var sql in statements)
                Assert.Equal("42000", (await Assert.ThrowsAsync<MySqlException>(() => RunAsync(login, sql))).SqlState);
        }

        try
        {
            await RunAsync(connection, $"""
                CREATE USER {reader} IDENTIFIED BY '{password}', {oper} IDENTIFIED BY '{password}', {weak} IDENTIFIED BY '{weak}', {old};
                GRANT FILE, SELECT ON *.* TO {weak}; GRANT EXECUTE ON {db}.* TO {old};
                CREATE DEFINER = it_gone@localhost PROCEDURE it_orphan() SELECT 1;
                """);
            var audit = (await RunAsync(connection, "CALL usp_sec_audit(1)"))[0];
            string[] Found(string code) => [.. audit.Where(r => (string)r["check_code"]! == code).Select(r => $"{r["principal_name"]}:{r["severity"]}")];
            Assert.Contains($"'{weak}'@'%':2", Found("LOGIN_PWD"));
            Assert.Contains($"'{old}'@'%':2", Found("LOGIN_PWD"));   // 암호 없음
            Assert.DoesNotContain(Found("LOGIN_PWD"), f => f.Contains(reader, StringComparison.Ordinal));
            Assert.Contains($"'{weak}'@'%':1", Found("GLOBAL_PERM"));
            Assert.Contains(Found("FILE_PERM").Concat((await RunAsync(connection, "CALL usp_sec_audit(NULL)"))[0].Select(r => $"{r["principal_name"]}:{r["check_code"]}")), f => f.StartsWith($"'{weak}'@'%':", StringComparison.Ordinal));
            Assert.Contains($"'{old}'@'%':1", Found("DEFINER"));
            Assert.Contains("it_gone@localhost:1", Found("DEFINER"));

            // 기본은 계획만. 두 번 실행해도 같다
            await RunAsync(connection, $"CALL usp_sec_grant_access('{reader}', NULL, NULL)");
            Assert.Equal(0L, await ScalarAsync(connection, mariaDb ? $"SELECT COUNT(*) FROM mysql.roles_mapping WHERE User = '{reader}'" : $"SELECT COUNT(*) FROM mysql.default_roles WHERE USER = '{reader}'"));
            for (var i = 0; i < 2; i++)
            {
                foreach (var call in new[] { $"('{reader}', NULL, TRUE)", $"('{oper}@%', 'OPERATOR', TRUE)" })
                    Assert.All((await RunAsync(connection, $"CALL usp_sec_grant_access{call}"))[0], r => Assert.True((string)r["status"]! is "SUCCESS" or "SKIPPED", $"{r["command"]}: {r["error_message"]}"));
            }

            await using (var login = As(reader))
            {
                await login.OpenAsync();
                foreach (var name in PerformanceNames.Where(n => n is not ("waits" or "snapshot_delta")))
                    await RunAsync(login, $"CALL {await MySqlCallAsync(connection, $"usp_perf_{name}")}");
                await RunAsync(login, "SELECT * FROM log_health_check");
                Assert.Equal(2, (await RunAsync(login, "CALL usp_describe_procedure('usp_perf_cpu')"))[0].Count);   // 역할만으로는 information_schema 에 보이지 않는다
                await DeniedAsync(login, "SELECT * FROM config_server", "DELETE FROM log_maintenance", "CALL usp_mon_collect_health(NULL, NULL, NULL, NULL, NULL, NULL)", "CALL usp_sec_audit(NULL)");
            }

            await using (var login = As(oper))
            {
                await login.OpenAsync();
                Assert.DoesNotContain((await RunAsync(login, "CALL usp_mon_collect_health(NULL, NULL, NULL, NULL, NULL, NULL)"))[0], r => ((string)r["verdict"]!).Contains("점검하지 못함", StringComparison.Ordinal));
                await RunAsync(login, "CALL usp_maint_statistics(NULL, NULL, NULL, NULL, NULL, FALSE, NULL)");
                // 큐를 직접 부를 수 있으면 아무 SQL 이나 관리자로 실행하게 된다
                await DeniedAsync(login, "SELECT * FROM config_server", "DELETE FROM log_maintenance", "CALL usp_maint_queue_create()", "CALL usp_maint_run_queue('x', TRUE, NULL, NULL)",
                    "CALL usp_maint_cleanup_history(1, 1, 1, 1, 1, TRUE)", "CALL usp_maint_database_option(NULL, NULL, NULL, TRUE)", "CREATE TEMPORARY TABLE tmp_maint_queue (id INT)");
            }
        }
        finally
        {
            await RunAsync(connection, $"DROP USER IF EXISTS {reader}, {oper}, {weak}, {old}");
            if (!roles) await RunAsync(connection, "DROP ROLE IF EXISTS dba_reader, dba_operator");
        }
    }

    /// <summary>MySQL · MariaDB 의 인자에는 기본값이 없다. 주지 않은 인자를 NULL 로 채운 호출문을 만든다 (p_execute 도 NULL = 계획만).</summary>
    private static async Task<string> MySqlCallAsync(MySqlConnection connection, string procedure, params (string Name, string Value)[] values)
    {
        var parameters = (await RunAsync(connection, $"SELECT PARAMETER_NAME AS name FROM information_schema.PARAMETERS WHERE SPECIFIC_SCHEMA = DATABASE() AND SPECIFIC_NAME = '{procedure}' ORDER BY ORDINAL_POSITION"))[0];
        return $"{procedure}({string.Join(", ", parameters.Select(p => values.FirstOrDefault(v => v.Name == (string)p["name"]!).Value ?? "NULL"))})";
    }

    public static async Task MySqlAsync(string connectionString)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        await RunAsync(connection, Tables);

        // System
        await RunAsync(connection, "CALL usp_log_error_handle(1062, '23000', 'dup', 'test', @id)");
        Assert.Equal(1L, await ScalarAsync(connection, "SELECT COUNT(*) FROM log_error"));

        // Maintenance (명령만, 이 DB 만)
        var backup = await MySqlCallAsync(connection, "usp_maint_backup", ("p_directory", "'/backup'"));
        var cleanup = await MySqlCallAsync(connection, "usp_maint_cleanup_history");
        foreach (var call in new[]
        {
            "usp_maint_database_list(NULL, TRUE)", backup, cleanup,
            "usp_maint_database_option(DATABASE(), NULL, NULL, FALSE)", "usp_maint_index(DATABASE(), 0, 0, 0, NULL, NULL, FALSE, NULL)", "usp_maint_integrity_check(DATABASE(), 'quick', NULL, FALSE, NULL)",
            "usp_maint_log_file(NULL, FALSE)", "usp_maint_query_store(NULL, FALSE)", "usp_maint_statistics(DATABASE(), NULL, NULL, NULL, NULL, FALSE, NULL)",
        })
        {
            await RunAsync(connection, $"CALL {call}");
        }
        Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM log_maintenance"));

        // Performance — 인자 수는 프로시저마다 다르다. 첫 인자(구역)만 채우고 나머지는 NULL (기본값)
        foreach (var name in PerformanceNames)
        {
            var parameters = (long)(await ScalarAsync(connection, $"SELECT COUNT(*) FROM information_schema.PARAMETERS WHERE SPECIFIC_SCHEMA = DATABASE() AND SPECIFIC_NAME = 'usp_perf_{name}'"))!;
            var arguments = string.Join(", ", new[] { "'ALL'" }.Concat(Enumerable.Repeat(name is "waits" or "snapshot_delta" ? "1" : "NULL", 1)).Concat(Enumerable.Repeat("NULL", 20)).Take((int)parameters));
            Assert.NotEmpty(await RunAsync(connection, $"CALL usp_perf_{name}({arguments})"));
        }

        // Transfer
        await RunAsync(connection, $"CALL usp_transfer_import_rule('R', '{RuleXml}', TRUE)");
        var built = await RunAsync(connection, "CALL usp_transfer_build_meta_data('R', FALSE, FALSE)");
        Assert.Equal("BUILT", built[0][0]["status"]);
        await RunAsync(connection, "CALL usp_transfer_export('R', 10, '[1]', NULL, 1, TRUE, FALSE, FALSE)");
        await RunAsync(connection, "CALL usp_transfer_clean('R', 10, '[1]', NULL, FALSE)");
        Assert.Equal(1L, await ScalarAsync(connection, "SELECT COUNT(*) FROM t_character"));
        await RunAsync(connection, "CALL usp_transfer_import('R', 1, NULL, 20, NULL, FALSE)");
        await AssertTransferredAsync(connection);

        // Model
        await RunAsync(connection, ModelTable + ModelView);
        await RunAsync(connection, "CALL usp_get_schema_from_db(NULL, @schema)");
        var equality = await RunAsync(connection, "CALL usp_check_schema_equality_between_json_and_catalog(@schema, NULL)");
        Assert.All(equality[0], row => Assert.Equal(0L, row["mismatch_count"]));
        var script = await RunAsync(connection, "CALL usp_create_full_script_from_json(@schema, NULL)");
        Assert.Equal(3, script[0].Count(row => (string)row["object_type"]! == "TABLE" && ((string)row["object_name"]!).StartsWith("t_", StringComparison.Ordinal)));
        await RunAsync(connection,
            """
            CREATE OR REPLACE VIEW it_view AS SELECT id FROM it_model WHERE grade > 1;
            ALTER TABLE it_model DROP FOREIGN KEY it_model_fk;
            ALTER TABLE it_model ADD CONSTRAINT it_model_fk FOREIGN KEY (char_id) REFERENCES t_character (id) ON DELETE CASCADE;
            ALTER TABLE it_model DROP CONSTRAINT it_model_ck;
            DROP INDEX it_index ON it_model;
            CREATE INDEX it_index ON it_model (grade);
            """);
        await RunAsync(connection, "CALL usp_get_schema_from_db(NULL, @changed)");
        var changed = await RunAsync(connection, "CALL usp_compare_schema_object(@schema, @changed, NULL)");
        Assert.Equal(["CHECK_CONSTRAINT", "FOREIGN_KEY", "INDEX", "VIEW"], ChangedTypes(changed[0]));
    }

    /// <param name="copyCatalog">모델 스크립트로 객체를 다시 만들어 볼 빈 DB</param>
    public static async Task SqlServerAsync(string connectionString, string copyCatalog)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        // 상태 점검 SP 는 권한이 없거나 실패한 구역을 예외 대신 메시지로 알린다
        var failures = new List<string>();
        connection.InfoMessage += (_, e) => { if (e.Message.Contains(" 불가: ", StringComparison.Ordinal)) failures.Add(e.Message); };

        await RunAsync(connection, Tables.Replace("varchar(50)", "nvarchar(50)").Replace("'한글", "N'한글"));

        // System — 오류 로그 SP 는 CATCH 안에서 부르며, 기록한 뒤 다시 오류를 낸다
        var logged = await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, "BEGIN TRY THROW 50001, N'dup', 1; END TRY BEGIN CATCH EXEC dbo.uspLogErrorHandle 50001, 16, 1, N'test', 1, N'dup', N'test'; END CATCH"));
        Assert.Contains("dup", logged.Message);
        Assert.Equal(1, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogError"));
        Assert.Equal(3, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogDatabase WHERE [Event] = N'CREATE_TABLE' AND [Object] LIKE N't[_]%'"));

        // Maintenance (명령만, 이 DB 만)
        foreach (var call in new[]
        {
            "uspMaintDatabaseList", "uspMaintBackup @Directory = N'/backup'", "uspMaintCleanupHistory", "uspMaintDatabaseOption @FixTargetRecoveryTime = 1", "uspMaintIndex @FragmentationLow = 0, @MinPageCount = 0",
            "uspMaintIntegrityCheck", "uspMaintLogFile @TargetSizeMB = 1", "uspMaintQueryStore", "uspMaintStatistics @ModificationPct = 0",
        })
        {
            Assert.NotEmpty(await RunAsync(connection, $"EXEC dbo.{call}"));
        }
        Assert.Equal(0, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogMaintenance"));

        // Performance — LocalDB 는 서버 오류 로그를 읽을 수 없어 상태 점검의 그 구역(G · D3)만 뺀다
        var localDb = await ScalarAsync(connection, "SELECT CONVERT(int, SERVERPROPERTY('IsLocalDB'))") is 1;
        foreach (var name in PerformanceNames)
        {
            var procedure = "uspPerf" + string.Concat(name.Split('_').Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
            var sample = name is "waits" or "snapshot_delta" ? ", @SampleSeconds = 1" : "";
            var section = name == "health" && localDb ? "A,B,C,D,E,F,D1,D2,D4,D5" : "ALL";
            // 실행 계획 XML 을 분석하는 두 SP 는 캐시가 크면 오래 걸린다 → 이 DB 의 캐시를 비우고 볼 계획 하나만 남긴다
            if (name is "index" or "query_plan")
            {
                await RunAsync(connection, "ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE");
                await RunAsync(connection, "SELECT c.nickname, i.price FROM t_item AS i JOIN t_character AS c ON c.id = i.char_id WHERE i.price > 0");
            }
            // 하나가 실패해도 나머지를 마저 불러 한 번에 알린다
            try
            {
                Assert.NotEmpty(await RunAsync(connection, $"EXEC dbo.{procedure} @Section = N'{section}'{sample}"));
            }
            catch (SqlException e)
            {
                failures.Add($"{procedure}: {e.Message}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));

        // Transfer
        await RunAsync(connection, $"EXEC dbo.uspTransferImportRule N'R', N'{RuleXml}'");
        await RunAsync(connection, "EXEC dbo.uspTransferBuildMetaData N'R', @CheckUnlisted = 0");
        Assert.Equal(3, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.TransferMetaData WHERE rule_set = N'R'"));
        await RunAsync(connection, "EXEC dbo.uspTransferExport N'R', 10, N'[1]', @TransferNo = 1");
        await RunAsync(connection, "EXEC dbo.uspTransferClean N'R', 10, N'[1]'");
        Assert.Equal(1, await ScalarAsync(connection, "SELECT COUNT(*) FROM t_character"));
        await RunAsync(connection, "EXEC dbo.uspTransferImport N'R', 1, @NewOwnerKey = 20");
        await AssertTransferredAsync(connection);

        // Model — 자기 자신과 같고, 스크립트로 빈 DB 에 다시 만든 것과도 같다
        foreach (var create in new[]
        {
            ModelTable, ModelView, "CREATE TYPE dbo.it_code FROM varchar(10)", "CREATE TRIGGER it_ddl ON DATABASE FOR CREATE_SYNONYM AS RETURN",
            "CREATE TYPE dbo.it_rows AS TABLE (id int NOT NULL, name nvarchar(20) NULL)", "CREATE SEQUENCE dbo.it_seq AS int",
            "ALTER TABLE it_model ADD price decimal(10,2) NULL, status int NOT NULL CONSTRAINT it_model_df DEFAULT 1, next_grade AS (grade + 1), code varchar(10) COLLATE Korean_Wansung_CI_AS NULL",
            "CREATE TYPE dbo.it_checked AS TABLE (id int CHECK (id > 0))", "CREATE TRIGGER it_model_tr ON it_model FOR INSERT AS RETURN",
            "CREATE XML SCHEMA COLLECTION dbo.it_xml AS N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"a\" type=\"xs:int\" /></xs:schema>'",
        })
        {
            await RunAsync(connection, create);
        }
        const string schema = "SET NOCOUNT ON; DECLARE @n int, @self sysname = DB_NAME(), @s XML(dbo.xsd_Schema), @script nvarchar(max); EXEC dbo.uspGetSchemaFromDB @self, @s OUTPUT;";
        Assert.Equal(0, await LastAsync(connection, schema + "EXEC @n = dbo.uspCheckSchemaEqualityBetweenXMLandCatalog @s, @self; SELECT @n AS n"));
        Assert.Equal(0, await LastAsync(connection, schema + $"EXEC @n = dbo.uspCreateFullScriptFromXml @s, N'{copyCatalog}', @script OUTPUT; SELECT @n AS n"));
        Assert.Equal(0, await LastAsync(connection, schema + $"EXEC @n = dbo.uspCheckSchemaEqualityBetweenXMLandCatalog @s, N'{copyCatalog}'; SELECT @n AS n"));

        // 새로 만든 것에서 종류마다 하나씩 바꾸면 그 16 가지만 다르다고 나온다
        foreach (var change in new[]
        {
            "CREATE SCHEMA it_extra", "DROP TYPE dbo.it_code; CREATE TYPE dbo.it_code FROM varchar(20)", "ALTER VIEW it_view AS SELECT id FROM it_model WHERE grade > 1",
            "ALTER TABLE it_model DROP CONSTRAINT it_model_fk; ALTER TABLE it_model ADD CONSTRAINT it_model_fk FOREIGN KEY (char_id) REFERENCES t_character (id) ON DELETE CASCADE",
            "ALTER TABLE it_model DROP CONSTRAINT it_model_ck", "DROP XML SCHEMA COLLECTION dbo.it_xml", "DISABLE TRIGGER it_ddl ON DATABASE",
            "DROP INDEX it_index ON it_model; CREATE INDEX it_index ON it_model (grade) WHERE grade > 5", "DROP TYPE dbo.it_rows; CREATE TYPE dbo.it_rows AS TABLE (id int NOT NULL, name nvarchar(30) NOT NULL)",
            "ALTER SEQUENCE dbo.it_seq INCREMENT BY 10 CYCLE", "ALTER TABLE it_model ALTER COLUMN price decimal(18,4) NULL",
            "ALTER TABLE it_model DROP CONSTRAINT it_model_df; ALTER TABLE it_model ADD CONSTRAINT it_model_df DEFAULT 2 FOR status",
            "ALTER TABLE it_model DROP COLUMN next_grade; ALTER TABLE it_model ADD next_grade AS (grade + 2)", "ALTER TABLE it_model ALTER COLUMN code varchar(10) COLLATE Latin1_General_BIN NULL",
            "DROP TYPE dbo.it_checked; CREATE TYPE dbo.it_checked AS TABLE (id int CHECK (id > 5))", "DISABLE TRIGGER it_model_tr ON it_model",
        })
        {
            await RunAsync(connection, $"EXEC [{copyCatalog}].sys.sp_executesql N'{change}'");
        }
        var changed = await RunAsync(connection, schema + $"DECLARE @t XML(dbo.xsd_Schema), @i int = 1; EXEC dbo.uspGetSchemaFromDB N'{copyCatalog}', @t OUTPUT; WHILE @i <= 17 BEGIN EXEC dbo.uspCompareSchemaObject @s, @t, @i; SET @i += 1; END");
        Assert.Equal(
            [
                "TABLE_COLUMN dbo.it_model.code DIFFERENT collation_name", "TABLE_COLUMN dbo.it_model.next_grade DIFFERENT computed_definition",
                "TABLE_COLUMN dbo.it_model.price DIFFERENT precision", "TABLE_COLUMN dbo.it_model.price DIFFERENT scale", "TABLE_COLUMN dbo.it_model.status DIFFERENT default_definition",
                "INDEX dbo.it_model.it_index DIFFERENT filter_definition", "INDEX dbo.it_model.it_index DIFFERENT has_filter", "INDEX dbo.it_model.it_index DIFFERENT is_unique",
                "TYPE dbo.it_checked DIFFERENT constraint_definition",
                "TYPE_COLUMN dbo.it_rows.name DIFFERENT data_length", "TYPE_COLUMN dbo.it_rows.name DIFFERENT is_nullable", "SEQUENCE dbo.it_seq DIFFERENT increment", "SEQUENCE dbo.it_seq DIFFERENT is_cycling",
                "TRIGGER dbo.it_model_tr DIFFERENT is_disabled",
                "SCHEMA it_extra TARGET_ONLY ", "ALIAS_TYPE dbo.it_code DIFFERENT max_length", "VIEW dbo.it_view DIFFERENT view_definition", "FOREIGN_KEY dbo.it_model.it_model_fk DIFFERENT delete_action",
                "CHECK_CONSTRAINT dbo.it_model.it_model_ck SOURCE_ONLY ", "XML_SCHEMA_COLLECTION dbo.it_xml SOURCE_ONLY ", "DATABASE_TRIGGER it_ddl DIFFERENT is_disabled",
            ],
            changed.SelectMany(set => set).Select(row => $"{row["object_type"]} {row["object_name"]} {row["difference"]} {row["field"]}"));
        Assert.Equal(16, await LastAsync(connection, schema + $"EXEC @n = dbo.uspCheckSchemaEqualityBetweenXMLandCatalog @s, N'{copyCatalog}'; SELECT @n AS n"));

        // 여기까지 SP 안에서 잡혀 기록만 된 오류가 없어야 한다
        Assert.Equal(1, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogError"));
    }

    /// <summary>실패가 성공으로 보이지 않는지: 트랜잭션 안의 오류 기록, 폴더 생성, 명세 파일 추출 · 비교.</summary>
    public static async Task SqlServerFailuresAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        const string missing = @"Z:\neo_it_missing";

        // 호출자가 연 트랜잭션 안의 오류: 전부 롤백하되 오류는 기록하고 호출자에게 다시 알린다
        await RunAsync(connection, "CREATE TABLE it_tran (id int)");
        foreach (var abort in new[] { "ON", "OFF" })
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection,
                $"SET XACT_ABORT {abort}; BEGIN TRAN; INSERT it_tran VALUES (1); BEGIN TRY THROW 50001, N'in tran {abort}', 1; END TRY BEGIN CATCH EXEC dbo.uspLogErrorHandle 50001, 16, 1, N'test', 1, N'in tran {abort}', N'test'; END CATCH"));
            Assert.Contains($"in tran {abort}", error.Message);
            Assert.Equal(0, await ScalarAsync(connection, "SELECT @@TRANCOUNT"));
            Assert.Equal(1, await ScalarAsync(connection, $"SELECT COUNT(*) FROM dbo.LogError WHERE ErrorMessage = N'in tran {abort}'"));
        }
        Assert.Equal(0, await ScalarAsync(connection, "SELECT COUNT(*) FROM it_tran"));

        // 폴더를 만들 수 없으면 실패를 돌려주고, 전체 추출은 거기서 멈춘다 (xp_create_subdir 의 메시지가 예외로 오므로 반환값은 테이블로 받는다)
        await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"SET XACT_ABORT OFF; DECLARE @r int; EXEC @r = dbo.uspCreateDirectory N'{missing}'; INSERT it_tran VALUES (@r)"));
        Assert.Equal(1, await ScalarAsync(connection, "SELECT id FROM it_tran"));
        await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"DECLARE @all dbo.UT_CATALOG; EXEC dbo.uspExtractSchemaAllIntoDirectory N'{missing}', @all"));
        Assert.Equal(1, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogError WHERE ErrorProcedure = N'dbo.uspExtractSchemaAllIntoDirectory' OR ErrorProcedure = N'uspExtractSchemaAllIntoDirectory'"));

        // xp_cmdshell 을 쓸 수 없으면(꺼짐 · Linux) 추출이 오류로 끝난다. 켜져 있어도 없는 드라이브라 bcp 가 실패한다
        await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"EXEC dbo.uspExtractSchemaIntoXMLFile N'master', N'{missing}'"));

        // 두 폴더 비교: 이 서버의 사용자 DB 를 모두 돌고(멈추지 않고), 파일이 없는 DB 는 NULL 로 알린다
        var compared = await RunAsync(connection, $"EXEC dbo.uspCheckSchemaEqualityBetweenTwoDirectories N'a', N'b', N'{missing}'");
        var self = Assert.Single(compared[^1], row => (string)row["CatalogName"]! == connection.Database);
        Assert.Null(self["MissMatchedCount"]);
    }

    /// <summary>매일 점검: 상태 점검 저장 · 성능 증가분 · 평소 값 비교 · 알림 중복 방지 · 이력 정리. 메일과 Agent 작업은 미리보기까지만 본다.</summary>
    public static async Task SqlServerMonitoringAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        const string notify = "EXEC dbo.uspMonNotify N'dba@example.com'";

        // 점검 기록이 하나도 없으면 "멈춤" 으로 알린다
        Assert.Contains("상태 점검이 멈춤", (string)(await RunAsync(connection, notify))[^1][0]["subject"]!);

        // 상태 점검: 돌려준 것과 저장한 것이 같고, 점검하지 못한 항목이 없다. 유지보수 실패는 위험으로 잡힌다
        await RunAsync(connection, "INSERT dbo.LogMaintenance (RunID, ProcedureName, DatabaseName, Action, Command, StartTime, Status, ErrorMessage) VALUES (NEWID(), N'it_proc', N'it_db', 'IT', N'IT', SYSDATETIME(), 'FAILED', N'<it & 실패>')");
        var health = (await RunAsync(connection, "EXEC dbo.uspMonCollectHealth"))[^1];
        Assert.DoesNotContain(health, row => ((string)row["verdict"]!).StartsWith("점검하지 못함", StringComparison.Ordinal));
        Assert.Equal(["BACKUP_FULL", "CHECKDB", "DB_STATE", "DISK"], health.Select(row => (string)row["check_code"]!).Intersect(["BACKUP_FULL", "CHECKDB", "DB_STATE", "DISK"]).Order(StringComparer.Ordinal));
        Assert.Equal((byte)2, Assert.Single(health, row => (string)row["check_code"]! == "MAINT")["severity"]);
        Assert.Equal(health.Count, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogHealthCheck"));

        // 알림: 값은 이스케이프하고, 이미 알린 문제는 다시 보내지 않으며, 간격이 지나면 다시 알린다
        var alert = (await RunAsync(connection, notify))[^1][0];
        Assert.Equal(false, alert["sent"]);
        Assert.Contains("&lt;it &amp; 실패&gt;", (string)alert["body"]!);
        await RunAsync(connection, "UPDATE dbo.LogHealthCheck SET NotifiedTime = SYSDATETIME() WHERE Severity = 2");
        await RunAsync(connection, "EXEC dbo.uspMonCollectHealth");
        Assert.Null((await RunAsync(connection, notify))[^1][0]["subject"]);
        await RunAsync(connection, "UPDATE dbo.LogHealthCheck SET NotifiedTime = DATEADD(HOUR, -25, SYSDATETIME()) WHERE NotifiedTime IS NOT NULL");
        Assert.NotNull((await RunAsync(connection, notify))[^1][0]["subject"]);

        // 메일을 보내지 못하면 오류로 끝나고, 알린 것으로 표시하지 않는다
        await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, notify + ", @ProfileName = N'it_missing_profile', @Execute = 1"));
        Assert.Equal(0, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogHealthCheck WHERE NotifiedTime > DATEADD(HOUR, -1, SYSDATETIME())"));

        // 점검이 멈춘 것도 한 번 알렸으면 간격 안에는 다시 알리지 않는다
        await RunAsync(connection, "UPDATE dbo.LogHealthCheck SET CheckTime = DATEADD(HOUR, -3, CheckTime), NotifiedTime = SYSDATETIME()");
        Assert.Contains("상태 점검이 멈춤", (string)(await RunAsync(connection, notify))[^1][0]["subject"]!);
        await RunAsync(connection, "INSERT dbo.LogHealthCheck (RunID, CheckTime, ServerName, CheckCode, TargetName, Severity, Verdict, NotifiedTime) VALUES (NEWID(), SYSDATETIME(), N's', 'MONITOR', N'd', 2, N'v', SYSDATETIME())");
        Assert.Null((await RunAsync(connection, notify))[^1][0]["subject"]);

        // 성능 수집: 처음은 기준값만, 다음부터 증가분. 누적값이 줄었으면 지금 값을 그대로 쓴다
        await RunAsync(connection, "EXEC dbo.uspMonCollectPerf");
        Assert.Equal(0, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogPerfMetric"));
        var first = (DateTime)(await ScalarAsync(connection, "SELECT CollectTime FROM dbo.PerfMetricState WHERE Category = 'SNAPSHOT'"))!;
        await RunAsync(connection, "UPDATE dbo.PerfMetricState SET MetricCount = 9000000000000000 WHERE MetricName = N'Transactions/sec'");
        await RunAsync(connection, $"{Wait(1)} EXEC dbo.uspMonCollectPerf");
        // 구간 길이는 두 수집 시각의 차이와 같아야 한다. 서버 시계가 보정되면 1초를 기다려도 1초보다 짧게 찍힐 수 있어 1초 이상인지는 보지 않는다
        var snapshots = (await RunAsync(connection, "SELECT CollectTime, ElapsedSec FROM dbo.LogPerfMetric WHERE Category = 'SNAPSHOT'"))[^1];
        var second = (DateTime)(await ScalarAsync(connection, "SELECT CollectTime FROM dbo.PerfMetricState WHERE Category = 'SNAPSHOT'"))!;
        Assert.True(snapshots.Count == 1, $"구간이 {snapshots.Count}개 저장됨. 수집 시각: {first:O}, {second:O}");
        Assert.Equal(((DateTime)snapshots[0]["CollectTime"]! - first).TotalSeconds, (double)(decimal)snapshots[0]["ElapsedSec"]!, 3);
        Assert.Equal(0, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogPerfMetric WHERE MetricCount < 0 OR TimeMs < 0 OR Amount < 0"));
        Assert.Equal(1, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogPerfMetric WHERE MetricName = N'Transactions/sec' AND MetricCount > 0"));

        // 평소 값 비교: 어제 같은 시간대(24시간 10분 전)와만 비교한다. 5시간 전의 큰 값은 섞이지 않는다
        await RunAsync(connection, """
            DELETE dbo.LogPerfMetric;
            INSERT dbo.LogPerfMetric (CollectTime, ElapsedSec, Category, MetricName, MetricCount, TimeMs, Amount)
            SELECT DATEADD(MINUTE, -m, SYSDATETIME()), 900, c, n, cnt, ms, a
            FROM (VALUES (10, 'SNAPSHOT', N'SNAPSHOT', 1, 0, 0), (300, 'SNAPSHOT', N'SNAPSHOT', 1, 0, 0), (1450, 'SNAPSHOT', N'SNAPSHOT', 1, 0, 0),
                         (10, 'WAIT', N'IT_SLOW', 10, 90000, 0), (300, 'WAIT', N'IT_SLOW', 10, 900000, 0), (1450, 'WAIT', N'IT_SLOW', 10, 18000, 0),
                         (10, 'WAIT', N'IT_SAME', 10, 90000, 0), (1450, 'WAIT', N'IT_SAME', 10, 80000, 0),
                         (10, 'WAIT', N'IT_NEW', 10, 50000, 0),
                         (10, 'GAUGE', N'Page life expectancy', 1, 0, 100), (1450, 'GAUGE', N'Page life expectancy', 1, 0, 1000)) v(m, c, n, cnt, ms, a)
            """);
        var compared = (await RunAsync(connection, "EXEC dbo.uspMonComparePerf"))[^1];
        Assert.Equal(["IT_SLOW", "IT_NEW", "Page life expectancy"], compared.Select(row => (string)row["metric_name"]!));
        Assert.Equal([5m, null, 10m], compared.Select(row => (decimal?)row["ratio"]));
        Assert.Contains("IT_SLOW", (string)(await RunAsync(connection, notify + ", 'DAILY'"))[^1][0]["body"]!);

        // 이력 정리
        await RunAsync(connection, "INSERT dbo.LogPerfMetric (CollectTime, ElapsedSec, Category, MetricName, MetricCount, TimeMs, Amount) VALUES ('20200101', 1, 'WAIT', N'IT_OLD', 1, 1, 1); UPDATE TOP (1) dbo.LogHealthCheck SET CheckTime = '20200101'");
        await RunAsync(connection, "EXEC dbo.uspMaintCleanupHistory @BackupHistoryDays = NULL, @JobHistoryDays = NULL, @MailHistoryDays = NULL, @Execute = 1");
        Assert.Equal(0, await ScalarAsync(connection, "SELECT (SELECT COUNT(*) FROM dbo.LogPerfMetric WHERE CollectTime < '20210101') + (SELECT COUNT(*) FROM dbo.LogHealthCheck WHERE CheckTime < '20210101')"));
        Assert.NotEqual(0, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogPerfMetric"));

        // Agent 작업: 기본은 계획만. 백업 · 유지보수 · 복원 테스트 작업은 꺼진 상태로 등록된다
        var jobs = (await RunAsync(connection, "EXEC dbo.uspMonInstallJobs N'o''dba@example.com'"))[^1];
        Assert.Equal(9, jobs.Count);
        Assert.Equal(5, jobs.Count(row => ((string)row["detail"]!).Contains("꺼짐", StringComparison.Ordinal)));
        Assert.Equal(0, await ScalarAsync(connection, "SELECT COUNT(*) FROM msdb.dbo.sysjobs WHERE name LIKE DB_NAME() + N' - %'"));
    }

    /// <summary>복원: FULL → DIFF → LOG 순서, 시점 지정, 백업 도중 추가된 파일, 덮어쓰기 거절, 실패해도 정리, 끊긴 체인.</summary>
    public static async Task SqlServerRestoreAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        var db = connection.Database;
        var target = db + "_restore";
        string Backup(string type, int no) => $"BACKUP {(type == "LOG" ? "LOG" : "DATABASE")} [{db}] TO DISK = N'{db}_{no}.bak' WITH INIT, CHECKSUM{(type == "DIFF" ? ", DIFFERENTIAL" : "")};";
        try
        {
            // 전체 백업이 없으면 복원 계획도 없다
            await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"EXEC dbo.uspMaintRestore N'{db}'"));

            await RunAsync(connection, $"ALTER DATABASE [{db}] SET RECOVERY FULL; CREATE TABLE it_restore (id int, at datetime2 DEFAULT SYSDATETIME());");
            await RunAsync(connection, $"INSERT it_restore (id) VALUES (1); {Backup("FULL", 1)} INSERT it_restore (id) VALUES (2); {Backup("LOG", 2)} INSERT it_restore (id) VALUES (3); {Backup("DIFF", 3)} INSERT it_restore (id) VALUES (4);");
            await RunAsync(connection, $"DECLARE @p nvarchar(500) = CONVERT(nvarchar(400), SERVERPROPERTY('InstanceDefaultDataPath')) + N'{db}_x.ndf'; EXEC (N'ALTER DATABASE [{db}] ADD FILE (NAME = N''it''''x'', FILENAME = N''' + @p + N''', SIZE = 8MB)'); {Wait(2)}");
            await RunAsync(connection, $"INSERT it_restore (id) VALUES (5); {Wait(1)} {Backup("LOG", 4)}");

            // 차등 백업이 있으면 그 앞의 로그 백업은 쓰지 않는다
            var plan = (await RunAsync(connection, $"EXEC dbo.uspMaintRestore N'{db}'"))[^1];
            Assert.Equal(["RESTORE_FULL", "RESTORE_DIFF", "RESTORE_LOG", "RECOVER"], plan.Select(row => (string)row["action"]!));
            Assert.All(plan, row => Assert.Equal("PLANNED", row["status"]));

            // 시점 지정: 5 를 넣기 1초 전
            await RunAsync(connection, $"DECLARE @at datetime2(0) = (SELECT DATEADD(SECOND, -1, at) FROM it_restore WHERE id = 5); EXEC dbo.uspMaintRestore N'{db}', @StopAt = @at, @Execute = 1");
            Assert.Equal(4, await ScalarAsync(connection, $"SELECT MAX(id) FROM [{target}].dbo.it_restore"));
            Assert.Equal(3, await ScalarAsync(connection, $"SELECT COUNT(*) FROM [{target}].sys.database_files"));

            // 이미 있는 DB 는 덮어쓰지 않고, 로그 백업이 닿지 않는 시점은 거절한다
            await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"EXEC dbo.uspMaintRestore N'{db}', @Execute = 1"));
            await RunAsync(connection, $"DROP DATABASE [{target}]");
            await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"EXEC dbo.uspMaintRestore N'{db}', @StopAt = '2099-01-01'"));

            // 복원 테스트: 복원 → CHECKDB → 삭제
            var tested = (await RunAsync(connection, $"EXEC dbo.uspMaintRestoreTest N'{db}', @Execute = 1"));
            Assert.Equal("SUCCESS", tested[^1][0]["status"]);
            Assert.Equal(["RESTORE_FULL", "RESTORE_DIFF", "RESTORE_LOG", "RECOVER", "CHECKDB", "DROP_DATABASE"], tested[^2].Select(row => (string)row["action"]!));
            Assert.Null(await ScalarAsync(connection, $"SELECT DB_ID(N'{db}_restore_test')"));

            // 로그 백업 파일이 없어졌으면 실패로 끝나고, 복원하다 만 DB 도 남기지 않는다
            await RunAsync(connection, DeleteBackup(4));
            await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"EXEC dbo.uspMaintRestoreTest N'{db}', @Execute = 1"));
            Assert.Equal(1, await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.LogMaintenance WHERE Action = 'RESTORE_LOG' AND Status = 'FAILED'"));
            Assert.Null(await ScalarAsync(connection, $"SELECT DB_ID(N'{db}_restore_test')"));

            // 로그를 버린(NUL) 뒤의 로그 백업은 이어지지 않는다
            await RunAsync(connection, $"INSERT it_restore (id) VALUES (6); BACKUP LOG [{db}] TO DISK = N'NUL'; INSERT it_restore (id) VALUES (7); {Backup("LOG", 5)}");
            var broken = await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"EXEC dbo.uspMaintRestore N'{db}'"));
            Assert.Contains("끊겼습니다", broken.Message);
        }
        finally
        {
            await RunAsync(connection, $"IF DB_ID(N'{target}') IS NOT NULL DROP DATABASE [{target}]");
            foreach (var no in Enumerable.Range(1, 5)) await RunAsync(connection, DeleteBackup(no));
            await RunAsync(connection, $"EXEC msdb.dbo.sp_delete_database_backuphistory N'{db}'");
        }

        string DeleteBackup(int no) => $"DECLARE @p nvarchar(500) = CONVERT(nvarchar(400), SERVERPROPERTY('InstanceDefaultBackupPath')); SET @p += IIF(RIGHT(@p, 1) IN (N'/', N'\\'), N'', IIF(LEFT(@p, 1) = N'/', N'/', N'\\')) + N'{db}_{no}.bak'; EXEC master.sys.xp_delete_files @p";
    }

    /// <summary>권한: 심어 둔 문제를 점검이 찾고, READER 는 진단을 모두 돌리되 데이터와 변경은 막히며, OPERATOR 는 계획만 볼 수 있다.</summary>
    public static async Task SqlServerSecurityAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        var tag = connection.Database[^8..];
        var (reader, oper, weak, gone) = ($"it_r_{tag}", $"it_o_{tag}", $"it_w_{tag}", $"it_g_{tag}");
        var password = $"It!{Guid.NewGuid():N}";
        var existed = await ScalarAsync(connection, "SELECT SUSER_ID(N'CommonDbReader')") is not null;
        try
        {
            await RunAsync(connection, $"""
                CREATE LOGIN {reader} WITH PASSWORD = '{password}'; CREATE LOGIN {oper} WITH PASSWORD = '{password}';
                CREATE LOGIN {gone} WITH PASSWORD = '{password}'; CREATE LOGIN {weak} WITH PASSWORD = '{weak}', CHECK_POLICY = OFF; ALTER LOGIN {weak} DISABLE;
                CREATE USER {gone} FOR LOGIN {gone}; CREATE USER {weak} FOR LOGIN {weak}; DROP LOGIN {gone};
                ALTER ROLE db_owner ADD MEMBER {weak}; GRANT CONTROL ON SCHEMA::dbo TO {weak};
                CREATE TABLE it_secret (id int); GRANT SELECT ON it_secret TO public;
                EXEC master.sys.sp_executesql N'GRANT CONTROL SERVER TO {weak}';
                """);
            var audit = (await RunAsync(connection, "EXEC dbo.uspSecAudit NULL, @MinSeverity = 1"))[^1];
            string[] Found(string name) => [.. audit.Where(row => (string)row["principal_name"]! == name).Select(row => $"{row["check_code"]}:{row["severity"]}").Order(StringComparer.Ordinal)];
            Assert.Equal(["DB_PERM:2", "DB_ROLE:1", "LOGIN_PWD:1", "SERVER_PERM:2"], Found(weak));
            Assert.Equal(["ORPHAN_USER:1"], Found(gone));
            Assert.Equal(["PUBLIC_PERM:1"], Found("public"));
            await RunAsync(connection, "REVOKE SELECT ON it_secret FROM public");

            // 두 번 실행해도 같다. 기본은 계획만
            await RunAsync(connection, $"EXEC dbo.uspSecGrantAccess N'{reader}'");
            Assert.Null(await ScalarAsync(connection, $"SELECT USER_ID(N'{reader}')"));
            for (var i = 0; i < 2; i++) await RunAsync(connection, $"EXEC dbo.uspSecGrantAccess N'{reader}', @Execute = 1; EXEC dbo.uspSecGrantAccess N'{oper}', 'OPERATOR', @Execute = 1");

            await using (var read = await LoginAsync(reader))
            {
                foreach (var name in await RunAsync(connection, "SELECT name FROM sys.procedures WHERE name LIKE 'uspPerf%' AND name <> 'uspPerfSnapshotDelta'") is [var rows] ? rows : [])
                    await ExecuteAsync(read, $"EXEC dbo.{name["name"]}");
                await ExecuteAsync(read, "EXEC dbo.uspPerfSnapshotDelta @SampleSeconds = 1; EXEC dbo.uspMonComparePerf; SELECT TOP (1) * FROM dbo.LogMaintenance");
                foreach (var denied in new[] { "SELECT * FROM it_secret", "DELETE dbo.LogError", "EXEC dbo.uspMaintBackup", "EXEC dbo.uspSecAudit", "EXEC dbo.uspSecGrantAccess N'sa'" })
                    Assert.Equal(229, (await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(read, denied))).Number);
            }
            await using (var operate = await LoginAsync(oper))
            {
                await RunAsync(operate, "EXEC dbo.uspMaintBackup");
                var health = (await RunAsync(operate, "EXEC dbo.uspMonCollectHealth"))[^1];
                Assert.DoesNotContain(health, row => ((string)row["verdict"]!).StartsWith("점검하지 못함", StringComparison.Ordinal));
                await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(operate, "EXEC dbo.uspMaintBackup @Execute = 1"));
                Assert.Equal(229, (await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(operate, "SELECT * FROM it_secret"))).Number);
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await RunAsync(connection, string.Concat(new[] { reader, oper }.Select(name =>
                $"IF EXISTS (SELECT 1 FROM msdb.sys.database_principals WHERE name = N'{name}') EXEC msdb.sys.sp_executesql N'DROP USER {name}'; ")));
            await RunAsync(connection, string.Concat(new[] { reader, oper, weak, gone }.Select(name => $"IF SUSER_ID(N'{name}') IS NOT NULL DROP LOGIN {name}; ")));
            if (!existed) await RunAsync(connection, "IF SUSER_ID(N'CommonDbReader') IS NOT NULL DROP SERVER ROLE CommonDbReader; EXEC msdb.sys.sp_executesql N'DROP ROLE IF EXISTS CommonDbReader'");
        }

        async Task<SqlConnection> LoginAsync(string name)
        {
            var other = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { UserID = name, Password = password, IntegratedSecurity = false, Pooling = false }.ConnectionString);
            await other.OpenAsync();
            return other;
        }

        // 진단의 결과 내용은 보지 않는다 (에러로그처럼 sysadmin 만 볼 수 있는 구역은 메시지만 남긴다)
        static async Task ExecuteAsync(SqlConnection on, string sql)
        {
            await using var command = new SqlCommand(sql, on) { CommandTimeout = 60 };
            await command.ExecuteNonQueryAsync();
        }
    }

    private static IEnumerable<string> ChangedTypes(IEnumerable<Dictionary<string, object?>> rows)
        => rows.Select(row => (string)row["object_type"]!).Distinct().Order(StringComparer.Ordinal);

    private static async Task<object?> LastAsync(DbConnection connection, string sql)
        => (await RunAsync(connection, sql))[^1][0].Values.First();

    private static readonly string[] PerformanceNames =
    [
        "instance_config", "cpu", "memory", "io", "waits", "locking", "query_plan", "index", "transaction_log", "temp_db", "session", "statistics", "health", "query_store", "snapshot_delta",
    ];

    /// <summary>계정 10 의 데이터를 계정 20 으로 옮긴 결과: 캐릭터 · 아이템은 그대로 돌아오고, 지갑은 더해진다.</summary>
    private static async Task AssertTransferredAsync(DbConnection connection)
    {
        var character = (await RunAsync(connection, "SELECT account_id, nickname, guild_id FROM t_character WHERE id = 1"))[0][0];
        Assert.Equal(20L, character["account_id"]);
        Assert.Equal("한글\"이름", character["nickname"]);
        Assert.Equal(0, character["guild_id"]);
        Assert.Equal(12345678901234.5678m, await ScalarAsync(connection, "SELECT price FROM t_item WHERE id = 100"));
        Assert.Equal(105, await ScalarAsync(connection, "SELECT gold FROM t_wallet WHERE account_id = 20"));
        Assert.Equal(0, await ScalarAsync(connection, "SELECT gold FROM t_wallet WHERE account_id = 10"));
    }

    private static async Task<object?> ScalarAsync(DbConnection connection, string sql)
        => (await RunAsync(connection, sql))[0][0].Values.First();

    /// <summary>SQL Server 시계가 실제로 그만큼 지날 때까지 기다린다. 바쁜 서버에서 WAITFOR DELAY 하나는 SYSDATETIME() 기준으로 일찍 끝난 적이 있다.</summary>
    private static string Wait(int seconds)
        => $"DECLARE @until datetime2 = DATEADD(SECOND, {seconds}, SYSDATETIME()); WHILE SYSDATETIME() < @until WAITFOR DELAY '00:00:00.100';";

    /// <summary>모든 결과셋을 읽는다. 진단 구역이 실패하면 예외 대신 <c>error</c> 열로 알려 주므로 그것도 실패로 본다.</summary>
    private static async Task<List<List<Dictionary<string, object?>>>> RunAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 60;
        await using var reader = await command.ExecuteReaderAsync();
        var sets = new List<List<Dictionary<string, object?>>>();
        do
        {
            if (reader.FieldCount == 0) continue;
            var rows = new List<Dictionary<string, object?>>();
            while (await reader.ReadAsync())
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                Assert.True(row.GetValueOrDefault("error") is null, $"{sql}\n→ {row.GetValueOrDefault("error")}");
                rows.Add(row);
            }
            sets.Add(rows);
        }
        while (await reader.NextResultAsync());
        return sets;
    }
}
