using Neo.CodeGen.Emit;
using Neo.CodeGen.Locking;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>.sqlproj Build 목록 갱신과 generate (쓰기 · --check · 손코드 충돌 방지).</summary>
public sealed class GeneratorTests
{
    private const string Project = "<Project>\r\n  <ItemGroup>\r\n    <Build Include=\"Config\\uspA.sql\" />\r\n    <Build Include=\"Other\\uspB.sql\" />\r\n  </ItemGroup>\r\n</Project>\r\n";

    [Fact]
    public void Updater_appends_generated_items_after_the_last_build_line()
    {
        var updated = SqlProjectUpdater.Update(Project, "Config/Generated", ["b.g.sql", "a.g.sql"]);

        Assert.Equal(
            "<Project>\r\n  <ItemGroup>\r\n    <Build Include=\"Config\\uspA.sql\" />\r\n    <Build Include=\"Other\\uspB.sql\" />\r\n"
            + "    <Build Include=\"Config\\Generated\\a.g.sql\" />\r\n    <Build Include=\"Config\\Generated\\b.g.sql\" />\r\n"
            + "  </ItemGroup>\r\n</Project>\r\n",
            updated);
    }

    [Fact]
    public void Updater_is_idempotent_and_removes_stale_items()
    {
        var once = SqlProjectUpdater.Update(Project, "Config\\Generated", ["a.g.sql", "b.g.sql"]);
        Assert.Same(once, SqlProjectUpdater.Update(once, "Config\\Generated", ["b.g.sql", "a.g.sql"]));

        var shrunk = SqlProjectUpdater.Update(once, "Config\\Generated", ["a.g.sql"]);
        Assert.DoesNotContain("b.g.sql", shrunk);
        Assert.Contains("Config\\uspA.sql", shrunk);
        Assert.Equal(["Config\\uspA.sql", "Other\\uspB.sql", "Config\\Generated\\a.g.sql"], SqlProjectUpdater.BuildItems(shrunk));
    }

    [Fact]
    public void Updater_keeps_lf_newlines()
    {
        var lf = Project.Replace("\r\n", "\n");
        var updated = SqlProjectUpdater.Update(lf, "Gen", ["x.g.sql"]);
        Assert.DoesNotContain("\r", updated);
        Assert.Contains("    <Build Include=\"Gen\\x.g.sql\" />\n", updated);
    }

    private const string Config = """
        { "layout": "package", "namespace": "Test", "root": ".",
          "outputs": { "sqlserver": "db/Test/Generated", "sqlserverProject": "db/Db.sqlproj" } }
        """;

    private const string Entity = """
        <Entity id="1" name="TestItem">
          <Field id="1" name="item_id" type="int32" key="true" identity="true" />
          <Field id="2" name="title" type="string(50)" />
          <Procedures><Crud ops="Get,Delete" /></Procedures>
        </Entity>
        """;

    private static TestModel Model(string project = Project)
    {
        var m = new TestModel(Config).Domain(Entity);
        Directory.CreateDirectory(Path.Combine(m.Directory, "db"));
        File.WriteAllText(Path.Combine(m.Directory, "db", "Db.sqlproj"), project);
        return m;
    }

    private static (IReadOnlyList<FileChange> Changes, DiagnosticBag Diagnostics) Generate(TestModel m, bool check)
    {
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        var d = new DiagnosticBag();
        return (new Generator(result).Run(check, d), d);
    }

    [Fact]
    public void Generate_writes_files_project_and_lock_then_check_passes()
    {
        using var m = Model();
        var generated = Path.Combine(m.Directory, "db", "Test", "Generated");

        var (check, _) = Generate(m, check: true);
        Assert.NotEmpty(check);
        Assert.False(Directory.Exists(generated));           // check 는 쓰지 않는다

        var (changes, d) = Generate(m, check: false);
        Assert.False(d.HasErrors);
        Assert.Equal(["TestItem.g.sql", "uspTestDeleteItem.g.sql", "uspTestGetItem.g.sql", "uspTestSchemaVersion.g.sql"],
            Directory.GetFiles(generated).Select(Path.GetFileName).Order());
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(Path.Combine(generated, "TestItem.g.sql"))[..3]);
        Assert.Contains("Test\\Generated\\TestItem.g.sql", File.ReadAllText(Path.Combine(m.Directory, "db", "Db.sqlproj")));
        Assert.True(File.Exists(Path.Combine(m.Directory, ModelLock.FileName)));
        Assert.Equal(6, changes.Count);                       // 4 파일 (스키마 버전 포함) + 프로젝트 + 잠금

        var (again, _) = Generate(m, check: true);
        Assert.Empty(again);
    }

    [Fact]
    public void Check_ignores_line_endings_but_not_content()
    {
        // 저장소는 LF 로 체크아웃된다 (.gitattributes eol=lf). 생성기는 CRLF 로 쓰므로, 줄 끝만 다른 파일은 같은 것으로 본다.
        using var m = Model();
        Generate(m, check: false);
        var file = Path.Combine(m.Directory, "db", "Test", "Generated", "TestItem.g.sql");
        var crlf = File.ReadAllBytes(file);
        Assert.Contains("\r\n", System.Text.Encoding.UTF8.GetString(crlf));
        File.WriteAllBytes(file, System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(crlf).Replace("\r\n", "\n")));

        var (again, _) = Generate(m, check: true);
        Assert.Empty(again);

        File.AppendAllText(file, "-- 손으로 고침\n");
        var (changed, _) = Generate(m, check: true);
        Assert.Contains(changed, c => c.FullPath == Path.GetFullPath(file));
    }

    [Fact]
    public void Generate_removes_files_it_no_longer_makes()
    {
        using var m = Model();
        Generate(m, check: false);
        m.Domain(Entity.Replace("Get,Delete", "Get"));

        var (changes, _) = Generate(m, check: false);

        var removed = Assert.Single(changes, c => c.Kind == FileChangeKind.Removed);
        Assert.EndsWith("uspTestDeleteItem.g.sql", removed.FullPath);
        Assert.DoesNotContain("uspTestDeleteItem", File.ReadAllText(Path.Combine(m.Directory, "db", "Db.sqlproj")));
    }

    [Fact]
    public void Hand_written_script_with_a_generated_name_blocks_generation()
    {
        using var m = Model(Project.Replace("Other\\uspB.sql", "Other\\TestItem.sql"));

        var (changes, d) = Generate(m, check: false);

        Assert.Empty(changes);
        Assert.Contains(d.Items, x => x.Severity == Severity.Error && x.Code == Codes.DuplicateDbObject);
        Assert.False(Directory.Exists(Path.Combine(m.Directory, "db", "Test", "Generated")));
        Assert.False(File.Exists(Path.Combine(m.Directory, ModelLock.FileName)));
    }
    [Fact]
    public void Other_engines_go_to_schema_and_programmable_without_bom()
    {
        using var m = new TestModel("""
            { "layout": "package", "namespace": "Test", "root": ".", "outputs": { "postgresql": "db/pg", "mariadb": "db/maria" } }
            """).Domain(Entity);
        var programmable = Path.Combine(m.Directory, "db", "pg", "programmable");
        Directory.CreateDirectory(programmable);
        File.WriteAllText(Path.Combine(programmable, "100_usp_hand.sql"), "-- 손으로 쓴 함수");
        File.WriteAllText(Path.Combine(programmable, "usp_old.g.sql"), "-- 더는 만들지 않는 생성 파일");

        var (changes, d) = Generate(m, check: false);

        Assert.False(d.HasErrors);
        Assert.Equal(["test_item.g.sql"], Directory.GetFiles(Path.Combine(m.Directory, "db", "pg", "schema")).Select(Path.GetFileName));
        Assert.Equal(["100_usp_hand.sql", "usp_test_delete_item.g.sql", "usp_test_get_item.g.sql", "usp_test_schema_version.g.sql"],
            Directory.GetFiles(programmable).Select(Path.GetFileName).Order(StringComparer.Ordinal));   // 손으로 쓴 파일은 그대로, 지난 생성 파일은 지운다
        Assert.Contains(changes, c => c.Kind == FileChangeKind.Removed && c.FullPath.EndsWith("usp_old.g.sql", StringComparison.Ordinal));
        Assert.Equal((byte)'-', File.ReadAllBytes(Path.Combine(m.Directory, "db", "pg", "schema", "test_item.g.sql"))[0]);   // Atlas 는 BOM 을 읽지 못한다
        Assert.True(File.Exists(Path.Combine(m.Directory, "db", "maria", "programmable", "usp_test_get_item.g.sql")));

        var (again, _) = Generate(m, check: true);
        Assert.Empty(again);
    }

    [Fact]
    public void Hand_written_procedure_missing_in_an_engine_is_reported()
    {
        using var m = new TestModel("""
            { "layout": "package", "namespace": "Test", "root": ".", "outputs": { "mysql": "db/my" } }
            """).Domain(Entity + """
            <Proc ref="uspTestPing" name="Ping" />
            <Proc ref="uspTestPong" name="Pong"><Engine engine="mysql" name="usp_pong_v2" /></Proc>
            """);
        var programmable = Path.Combine(m.Directory, "db", "my", "programmable");
        Directory.CreateDirectory(programmable);
        File.WriteAllText(Path.Combine(programmable, "100_usp_test_ping.sql"), "DELIMITER //\nCREATE PROCEDURE usp_test_ping()\nBEGIN END //");

        var (_, d) = Generate(m, check: true);

        var missing = Assert.Single(d.Items, x => x.Code == Codes.ProcMissingEngine);
        Assert.Equal(Severity.Warning, missing.Severity);
        Assert.Contains("usp_pong_v2", missing.Message);
    }
}
