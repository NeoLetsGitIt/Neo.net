using Neo.CodeGen.Emit.CSharp;
using Neo.CodeGen.Emit.MySql;
using Neo.CodeGen.Emit.PostgreSql;
using Neo.CodeGen.Emit.SqlServer;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Tests;

/// <summary>시각은 UTC 로 저장한다 (docs/ENTITY_CODEGEN.md §5): now · utcnow 는 같은 UTC 기본값, C# 은 DateTimeKind.Utc 로 읽는다.</summary>
public sealed class UtcTimeTests
{
    private const string Entities = """
        <Entity id="1" name="TestStamp" plural="TestStamps">
          <Field id="1" name="stamp_id" type="int32" key="true" identity="true" />
          <Field id="2" name="created" type="datetime(3)" default="now" api="read" />
          <Field id="3" name="changed" type="datetime(3)" default="utcnow" api="read" />
          <Field id="4" name="day" type="date" default="now" api="read" />
          <Field id="5" name="seen" type="datetime(0)" nullable="true" />
          <Procedures><Crud ops="Get,Insert" /></Procedures>
        </Entity>
        """;

    private static EntityModel Model()
    {
        using var m = new TestModel().Domain(Entities);
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        return result.Model;
    }

    [Fact]
    public void Now_and_utcnow_are_the_same_utc_default()
    {
        var fields = Model().Entities.Single().Fields;
        Assert.All(fields.Where(f => f.Default is not null), f => Assert.Equal(DefaultKeyword.UtcNow, f.Default));
    }

    [Fact]
    public void Every_engine_uses_a_utc_clock()
    {
        var model = Model();
        var sqlServer = new SqlServerEmitter(model, _ => "Test.entity.xml").Emit().Single(f => f.Path.EndsWith("TestStamp.g.sql", StringComparison.Ordinal)).Content;
        Assert.Contains("[DF_TestStamp_created] DEFAULT (SYSUTCDATETIME())", sqlServer);
        Assert.Contains("[DF_TestStamp_changed] DEFAULT (SYSUTCDATETIME())", sqlServer);
        Assert.Contains("[DF_TestStamp_day] DEFAULT (CAST(SYSUTCDATETIME() AS DATE))", sqlServer);
        Assert.DoesNotContain("SYSDATETIME()", sqlServer);

        var postgres = new PostgreSqlEmitter(model, _ => "Test.entity.xml").Emit().Schema.Single().Content;
        Assert.Matches(@"created\s+timestamptz\(3\)\s+NOT NULL DEFAULT now\(\)", postgres);   // timestamptz 는 시점 — UTC 로 읽힌다
        Assert.Matches(@"day\s+date\s+NOT NULL DEFAULT \(now\(\) AT TIME ZONE 'utc'\)::date", postgres);

        foreach (var engine in new[] { Engine.MySql, Engine.MariaDb })
        {
            var (schema, programmable) = new MySqlEmitter(model, _ => "Test.entity.xml", engine).Emit();
            var table = schema.Single().Content;
            Assert.Matches(@"created\s+DATETIME\(3\)\s+NOT NULL DEFAULT \(UTC_TIMESTAMP\(3\)\)", table);
            Assert.Matches(@"day\s+DATE\s+NOT NULL DEFAULT \(UTC_DATE\(\)\)", table);
            Assert.DoesNotContain("CURRENT_TIMESTAMP", table + string.Concat(programmable.Select(p => p.Content)));
        }
    }

    [Fact]
    public void Csharp_reads_datetime_as_utc()
    {
        var repository = new CSharpEmitter(Model(), "Neo.Test", _ => "Test.entity.xml").Emit()
            .Single(f => f.Path == "TestStampRepository.g.cs").Content;

        Assert.Matches(@"DateTime\.SpecifyKind\(r\.GetFieldValue<DateTime>\(o1\), DateTimeKind\.Utc\)", repository);
        Assert.Contains("r.IsDBNull(o4) ? null : DateTime.SpecifyKind(r.GetFieldValue<DateTime>(o4), DateTimeKind.Utc)", repository);
        Assert.Contains("r.GetFieldValue<DateOnly>(o3)", repository);   // 날짜는 시간대가 없다
    }
}
