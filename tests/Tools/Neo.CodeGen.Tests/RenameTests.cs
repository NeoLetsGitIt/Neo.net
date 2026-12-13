using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>
/// 이름 변경 → 데이터를 보존하는 rename 기록 (docs/ENTITY_CODEGEN.md §10.1):
/// SQL Server 는 .refactorlog, PostgreSQL · MySQL · MariaDB 는 migrations/ 의 ALTER … RENAME + atlas.sum.
/// </summary>
public sealed class RenameTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 9, 30, 15, DateTimeKind.Utc);

    private const string Config = """
        { "layout": "package", "namespace": "Test", "root": ".",
          "outputs": { "sqlserver": "db/Test/Generated", "sqlserverProject": "db/Db.sqlproj",
                       "postgresql": "pg", "mysql": "my", "mariadb": "maria" } }
        """;

    private const string Project = "<Project>\r\n  <ItemGroup>\r\n    <Build Include=\"Other\\uspB.sql\" />\r\n  </ItemGroup>\r\n</Project>\r\n";

    private static string Entity(string title = "title", string table = "", string label = "label") => $"""
        <Entity id="1" name="TestItem"{table}>
          <Field id="1" name="item_id" type="int32" key="true" identity="true" />
          <Field id="2" name="{title}" type="string(50)" />
          <Field id="3" name="{label}" type="string(60)"><Computed>{"{"}{title}{"}"}</Computed></Field>
          <Procedures><Crud ops="Get" /></Procedures>
        </Entity>
        """;

    /// <summary>처음 생성 (잠금 파일 · 기준 마이그레이션까지) 한 모델.</summary>
    private static TestModel Baseline()
    {
        var m = new TestModel(Config).Domain(Entity());
        Directory.CreateDirectory(Path.Combine(m.Directory, "db"));
        File.WriteAllText(Path.Combine(m.Directory, "db", "Db.sqlproj"), Project);
        foreach (var engine in new[] { "pg", "my", "maria" })
        {
            var migrations = Path.Combine(m.Directory, engine, "migrations");
            Directory.CreateDirectory(migrations);
            var init = "CREATE TABLE test_item (item_id int);\n"u8.ToArray();
            File.WriteAllBytes(Path.Combine(migrations, "20261201000000_init.sql"), init);
            File.WriteAllText(Path.Combine(migrations, "atlas.sum"), RenameEmitter.AtlasSum([("20261201000000_init.sql", init)]));
        }
        var (_, d) = Generate(m, check: false);
        Assert.False(d.HasErrors, string.Join("\n", d.Items));
        return m;
    }

    private static (IReadOnlyList<FileChange> Changes, DiagnosticBag Diagnostics) Generate(TestModel m, bool check)
    {
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        var d = new DiagnosticBag();
        d.AddRange(result.Diagnostics.Items);
        return (new Generator(result, Now).Run(check, d), d);
    }

    private static string Read(TestModel m, params string[] path) => File.ReadAllText(Path.Combine([m.Directory, .. path]));

    [Fact]
    public void Field_rename_is_recorded_for_every_engine_once()
    {
        using var m = Baseline();
        Assert.False(File.Exists(Path.Combine(m.Directory, "db", "neo-codegen.refactorlog")));   // rename 이 없으면 아무것도 쓰지 않는다
        m.Domain(Entity(title: "name"));

        var (changes, d) = Generate(m, check: false);

        Assert.Contains(d.Items, x => x.Code == Codes.FieldRenamed && x.Severity == Severity.Warning);
        // SQL Server: 프로젝트에 켜진 RefactorLog 가 없으면 neo-codegen.refactorlog 를 만들고 등록한다
        var log = Read(m, "db", "neo-codegen.refactorlog");
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Operations Version=\"1.0\" xmlns=\"http://schemas.microsoft.com/sqlserver/dac/Serialization/2012/02\">", log);
        Assert.Contains("<Operation Name=\"Rename Refactor\" Key=\"", log);
        Assert.Contains("ChangeDateTime=\"12/08/2026 09:30:15\"", log);
        Assert.Contains("<Property Name=\"ElementName\" Value=\"[dbo].[TestItem].[title]\" />", log);
        Assert.Contains("<Property Name=\"ElementType\" Value=\"SqlSimpleColumn\" />", log);
        Assert.Contains("<Property Name=\"ParentElementName\" Value=\"[dbo].[TestItem]\" />", log);
        Assert.Contains("<Property Name=\"NewName\" Value=\"name\" />", log);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(Path.Combine(m.Directory, "db", "neo-codegen.refactorlog"))[..3]);   // SSDT 파일처럼 BOM
        Assert.Contains("<RefactorLog Include=\"neo-codegen.refactorlog\" />", Read(m, "db", "Db.sqlproj"));

        // PostgreSQL · MySQL · MariaDB: 데이터 보존 RENAME 마이그레이션 + atlas.sum
        foreach (var engine in new[] { "pg", "my", "maria" })
        {
            var migration = Read(m, engine, "migrations", "20261208093015_neo_rename.sql");
            Assert.Contains("ALTER TABLE test_item RENAME COLUMN title TO name;\n", migration);
            Assert.DoesNotContain("\r", migration);
            AssertAtlasSum(Path.Combine(m.Directory, engine, "migrations"));
        }
        Assert.Contains(changes, c => c.FullPath.EndsWith("20261208093015_neo_rename.sql", StringComparison.Ordinal));

        // 잠금 파일이 함께 갱신되므로 다시 생성해도 같다 (한 번만 기록)
        var (again, _) = Generate(m, check: true);
        Assert.Empty(again);
    }

    [Fact]
    public void Check_mode_reports_a_pending_rename_without_writing()
    {
        using var m = Baseline();
        m.Domain(Entity(title: "name"));

        var (changes, _) = Generate(m, check: true);

        Assert.Contains(changes, c => c.FullPath.EndsWith("neo-codegen.refactorlog", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.FullPath.EndsWith(Path.Combine("pg", "migrations", "atlas.sum"), StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(m.Directory, "db", "neo-codegen.refactorlog")));
        Assert.Single(Directory.GetFiles(Path.Combine(m.Directory, "pg", "migrations"), "*.sql"));
    }

    [Fact]
    public void Table_rename_comes_first_and_columns_follow_the_new_name()
    {
        using var m = Baseline();
        m.Domain(Entity(title: "name", table: " table=\"TestThing\"", label: "caption"));

        Generate(m, check: false);

        var log = Read(m, "db", "neo-codegen.refactorlog");
        var table = log.IndexOf("Value=\"[dbo].[TestItem]\" />\r\n    <Property Name=\"ElementType\" Value=\"SqlTable\" />", StringComparison.Ordinal);
        var column = log.IndexOf("Value=\"[dbo].[TestThing].[title]\"", StringComparison.Ordinal);
        Assert.True(table >= 0 && column > table, log);
        Assert.Contains("<Property Name=\"ParentElementName\" Value=\"[dbo]\" />\r\n    <Property Name=\"ParentElementType\" Value=\"SqlSchema\" />\r\n    <Property Name=\"NewName\" Value=\"TestThing\" />", log);
        Assert.Contains("Value=\"[dbo].[TestThing].[label]\" />\r\n    <Property Name=\"ElementType\" Value=\"SqlComputedColumn\" />", log);   // 계산 컬럼

        Assert.Contains("ALTER TABLE test_item RENAME TO test_thing;\nALTER TABLE test_thing RENAME COLUMN title TO name;\n", Read(m, "pg", "migrations", "20261208093015_neo_rename.sql"));
        Assert.Contains("RENAME TABLE test_item TO test_thing;\nALTER TABLE test_thing RENAME COLUMN title TO name;\n", Read(m, "my", "migrations", "20261208093015_neo_rename.sql"));
    }

    [Fact]
    public void Active_project_refactorlog_is_used_and_commented_out_ones_are_ignored()
    {
        using var m = Baseline();
        var project = Path.Combine(m.Directory, "db", "Db.sqlproj");
        // 주석 처리한 항목은 SSDT 가 읽지 않는다 — 여기에 쓰면 rename 이 배포에 실리지 않는다
        File.WriteAllText(project, Read(m, "db", "Db.sqlproj").Replace("</Project>",
            "  <!--\r\n  <ItemGroup>\r\n    <RefactorLog Include=\"Old.refactorlog\" />\r\n  </ItemGroup>\r\n  -->\r\n  <ItemGroup>\r\n    <RefactorLog Include=\"Main.refactorlog\" />\r\n  </ItemGroup>\r\n</Project>"));
        m.Domain(Entity(title: "name"));

        Generate(m, check: false);

        Assert.Contains("[dbo].[TestItem].[title]", Read(m, "db", "Main.refactorlog"));
        Assert.False(File.Exists(Path.Combine(m.Directory, "db", "Old.refactorlog")));
        Assert.False(File.Exists(Path.Combine(m.Directory, "db", "neo-codegen.refactorlog")));
        Assert.Equal(["Main.refactorlog"], Generator.ActiveRefactorLogs(Read(m, "db", "Db.sqlproj")));
    }

    [Fact]
    public void Two_active_refactorlogs_block_a_rename()
    {
        using var m = Baseline();
        var project = Path.Combine(m.Directory, "db", "Db.sqlproj");
        File.WriteAllText(project, Read(m, "db", "Db.sqlproj").Replace("</Project>",
            "  <ItemGroup>\r\n    <RefactorLog Include=\"A.refactorlog\" />\r\n    <RefactorLog Include=\"B.refactorlog\" />\r\n  </ItemGroup>\r\n</Project>"));

        var (_, plain) = Generate(m, check: true);   // rename 이 없으면 경고만
        Assert.Contains(plain.Items, x => x.Code == Codes.RefactorLogConflict && x.Severity == Severity.Warning);

        m.Domain(Entity(title: "name"));
        var (changes, d) = Generate(m, check: false);

        Assert.Contains(d.Items, x => x.Code == Codes.RefactorLogConflict && x.Severity == Severity.Error);
        Assert.Empty(changes);                                                            // 아무것도 쓰지 않는다 (잠금 파일도)
        Assert.Single(Directory.GetFiles(Path.Combine(m.Directory, "pg", "migrations"), "*.sql"));
    }

    [Fact]
    public void Refactorlog_keeps_existing_operations_and_newlines()
    {
        const string existing = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Operations Version=\"1.0\" xmlns=\"http://schemas.microsoft.com/sqlserver/dac/Serialization/2012/02\">\r\n"
            + "  <Operation Name=\"Rename Refactor\" Key=\"75a547e4-efa4-4fcd-bfe9-c142d7fe9d06\" ChangeDateTime=\"01/12/2026 14:39:52\">\r\n"
            + "    <Property Name=\"ElementName\" Value=\"[dbo].[LogError].[NestLvel]\" />\r\n  </Operation>\r\n</Operations>";
        using var m = Baseline();
        m.Domain(Entity(title: "name"));
        var result = m.Analyze();
        var ops = RenameEmitter.From(result.Model, result.Changes);

        var updated = RenameEmitter.RefactorLog(existing, ops, "seed", Now);

        Assert.StartsWith(existing[..existing.LastIndexOf("</Operations>", StringComparison.Ordinal)], updated);
        Assert.EndsWith("  </Operation>\r\n</Operations>", updated);
        Assert.DoesNotContain("\r\r", updated);
        Assert.Equal(2, updated.Split("<Operation ").Length - 1);
        Assert.Same(updated, RenameEmitter.RefactorLog(updated, ops, "seed", Now));                 // 같은 변경 (같은 Key) 은 다시 넣지 않는다
        Assert.NotEqual(updated, RenameEmitter.RefactorLog(updated, ops, "other lock", Now));       // 다른 잠금 상태에서의 같은 이름 변경은 새 항목
    }

    [Fact]
    public void Reverting_a_rename_is_another_rename()
    {
        using var m = Baseline();
        m.Domain(Entity(title: "name"));
        Generate(m, check: false);
        m.Domain(Entity());

        var later = Now.AddMinutes(1);
        var result = m.Analyze();
        new Generator(result, later).Run(check: false, new DiagnosticBag());

        Assert.Contains("ALTER TABLE test_item RENAME COLUMN name TO title;", Read(m, "pg", "migrations", "20261208093115_neo_rename.sql"));
        Assert.Equal(2, Read(m, "db", "neo-codegen.refactorlog").Split("<Operation ").Length - 1);
        AssertAtlasSum(Path.Combine(m.Directory, "pg", "migrations"));
    }

    [Theory]
    [InlineData("CommonDB.PostgreSQL")]
    [InlineData("CommonDB.MySql")]
    [InlineData("CommonDB.MariaDB")]
    public void Atlas_sum_matches_what_atlas_wrote(string project)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Packages.props"))) dir = dir.Parent;
        AssertAtlasSum(Path.Combine(dir!.FullName, "database", project, "migrations"));
    }

    private static void AssertAtlasSum(string migrations)
    {
        var files = Directory.GetFiles(migrations, "*.sql").Select(f => (Path.GetFileName(f), File.ReadAllBytes(f)));
        Assert.Equal(File.ReadAllText(Path.Combine(migrations, "atlas.sum")).ReplaceLineEndings("\n"), RenameEmitter.AtlasSum(files));
    }
}
