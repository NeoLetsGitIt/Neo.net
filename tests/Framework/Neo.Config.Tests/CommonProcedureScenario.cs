using System.Data.Common;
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
        Assert.Equal(0m, await ScalarAsync(connection, "SELECT sum(mismatch_count) FROM usp_check_schema_equality_between_json_and_catalog(usp_get_schema_from_db())"));
        Assert.Equal(3L, await ScalarAsync(connection, "SELECT count(*) FROM usp_create_full_script_from_json(usp_get_schema_from_db()) WHERE object_type = 'TABLE' AND object_name LIKE 'public.t\\_%'"));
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
        foreach (var call in new[]
        {
            "usp_maint_database_list(NULL, TRUE)", "usp_maint_backup(DATABASE(), NULL, '/backup', NULL, NULL, FALSE)", "usp_maint_cleanup_history(NULL, NULL, NULL, NULL, FALSE)",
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
        await RunAsync(connection, "CALL usp_get_schema_from_db(NULL, @schema)");
        var equality = await RunAsync(connection, "CALL usp_check_schema_equality_between_json_and_catalog(@schema, NULL)");
        Assert.All(equality[0], row => Assert.Equal(0L, row["mismatch_count"]));
        var script = await RunAsync(connection, "CALL usp_create_full_script_from_json(@schema, NULL)");
        Assert.Equal(3, script[0].Count(row => (string)row["object_type"]! == "TABLE" && ((string)row["object_name"]!).StartsWith("t_", StringComparison.Ordinal)));
    }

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
