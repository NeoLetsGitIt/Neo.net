using Neo.CodeGen.Emit;
using Neo.CodeGen.Emit.CSharp;
using Neo.CodeGen.Emit.MySql;
using Neo.CodeGen.Emit.PostgreSql;
using Neo.CodeGen.Emit.SqlServer;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>
/// 동시성 토큰 (docs/ENTITY_CODEGEN.md §6.6): rowversion 필드 → SQL Server ROWVERSION / 그 밖 BIGINT (+1),
/// Update · Delete 의 마지막 파라미터 (NULL 이면 검사 안 함) · 다르면 412 · API 는 ETag / If-Match.
/// </summary>
public sealed class RowVersionTests
{
    private const string Entities = """
        <Entity id="1" name="TestDoc" plural="TestDocs">
          <Field id="1" name="doc_id" type="int32" key="true" identity="true" />
          <Field id="2" name="title" type="string(50)" />
          <Field id="3" name="row_version" type="rowversion" />
          <Procedures><Crud ops="Get,List,Insert,Update,Delete" /></Procedures>
          <Api mode="crud" route="docs" read="public" write="public" />
        </Entity>
        """;

    private static EntityModel Model(string entities = Entities)
    {
        using var m = new TestModel().Domain(entities);
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        return result.Model;
    }

    [Fact]
    public void Rowversion_is_read_only_and_never_written()
    {
        var entity = Model().Entities.Single();
        var version = Assert.Single(entity.Fields, f => f.IsRowVersion);

        Assert.Equal(version, entity.RowVersion);
        Assert.Equal(ApiAccess.Read, version.Api);                       // api 를 적지 않으면 read
        Assert.DoesNotContain(version, CrudShape.InsertFields(entity));
        Assert.DoesNotContain(version, CrudShape.UpdateFields(entity));
        Assert.DoesNotContain(version, CrudShape.WriteFields(entity));
        Assert.Contains(version, CrudShape.ReadFields(entity));
    }

    [Theory]
    [InlineData("""<Field id="3" name="row_version" type="rowversion" nullable="true" />""", Codes.RowVersionRule)]
    [InlineData("""<Field id="3" name="row_version" type="rowversion" defaultValue="1" />""", Codes.RowVersionRule)]
    [InlineData("""<Field id="3" name="row_version" type="rowversion" api="read,write" />""", Codes.ApiRule)]
    [InlineData("""<Field id="3" name="row_version" type="rowversion"><DbType engine="sqlserver">BINARY(8)</DbType></Field>""", Codes.RowVersionRule)]
    [InlineData("""<Field id="3" name="row_version" type="rowversion" /><Field id="4" name="row_version2" type="rowversion" />""", Codes.RowVersionRule)]
    public void Rowversion_rules(string field, string code)
    {
        using var m = new TestModel().Domain($"""
            <Entity id="1" name="TestDoc" plural="TestDocs">
              <Field id="1" name="doc_id" type="int32" key="true" identity="true" />
              <Field id="2" name="title" type="string(50)" />
              {field}
            </Entity>
            """);
        ResultAssert.HasError(m.Analyze(), code);
    }

    [Fact]
    public void Domain_errors_cannot_take_code_412()
    {
        using var m = new TestModel().Domain("""<Error code="412" kind="Conflict" key="test.version" />""");
        ResultAssert.HasError(m.Analyze(), Codes.ErrorCodeRule);
    }

    [Fact]
    public void Sql_server_uses_rowversion_and_returns_412_when_it_differs()
    {
        var files = new SqlServerEmitter(Model(), _ => "Test.entity.xml").Emit().ToList();
        string File(string name) => files.Single(f => f.Path.EndsWith(name, StringComparison.Ordinal)).Content;

        Assert.Matches(@"\[row_version\]\s+ROWVERSION NOT NULL", File("TestDoc.g.sql"));
        Assert.Contains("CAST([row_version] AS BIGINT) AS [row_version]", File("uspTestGetDoc.g.sql"));   // 클라이언트에는 정수

        var update = File("uspTestUpdateDoc.g.sql");
        Assert.Matches(@"@RowVersion\tBIGINT\t= NULL\r?\nAS", update);                                // 맨 뒤, 선택
        Assert.Contains("@ERROR_VERSION_MISMATCH\tINT = 412;", update);
        Assert.Contains("AND\t\t(@RowVersion IS NULL OR [row_version] = CAST(@RowVersion AS BINARY(8)))", update);
        Assert.Contains("RETURN @ERROR_VERSION_MISMATCH;", update);
        Assert.DoesNotContain("[row_version] =", update.Split("WHERE")[0]);                          // SET 에는 없다 (DB 가 바꾼다)

        var delete = File("uspTestDeleteDoc.g.sql");
        Assert.Contains("RETURN @ERROR_VERSION_MISMATCH;", delete);
        Assert.DoesNotContain("RETURN @ERROR_VERSION_MISMATCH", File("uspTestGetDoc.g.sql"));      // 조회는 버전을 보지 않는다
    }

    [Fact]
    public void Other_engines_increment_a_bigint_and_raise_412()
    {
        var model = Model();
        var postgres = new PostgreSqlEmitter(model, _ => "Test.entity.xml").Emit();
        Assert.Matches(@"row_version\s+bigint\s+NOT NULL DEFAULT 1", postgres.Schema.Single().Content);
        var pgUpdate = postgres.Programmable.Single(f => f.Path.EndsWith("usp_test_update_doc.g.sql", StringComparison.Ordinal)).Content;
        Assert.Contains("p_row_version  bigint DEFAULT NULL", pgUpdate);
        Assert.Contains("row_version = row_version + 1", pgUpdate);
        Assert.Contains("ERRCODE = 'TS412'", pgUpdate);
        Assert.Contains("ERRCODE = 'TS412'", postgres.Programmable.Single(f => f.Path.EndsWith("usp_test_delete_doc.g.sql", StringComparison.Ordinal)).Content);

        foreach (var engine in new[] { Engine.MySql, Engine.MariaDb })
        {
            var (schema, programmable) = new MySqlEmitter(model, _ => "Test.entity.xml", engine).Emit();
            Assert.Matches(@"row_version\s+BIGINT\s+NOT NULL DEFAULT 1", schema.Single().Content);
            var update = programmable.Single(f => f.Path.EndsWith("usp_test_update_doc.g.sql", StringComparison.Ordinal)).Content;
            Assert.Matches(@"IN p_row_version  BIGINT\r?\n\)", update);
            Assert.Contains("row_version = row_version + 1", update);
            Assert.Contains("SIGNAL SQLSTATE 'TS412'", update);
            Assert.Contains("SIGNAL SQLSTATE 'TS003'", programmable.Single(f => f.Path.EndsWith("usp_test_delete_doc.g.sql", StringComparison.Ordinal)).Content);   // 3 자리
        }
    }

    [Fact]
    public void Csharp_passes_the_version_and_maps_etag_and_if_match()
    {
        var files = new CSharpEmitter(Model(), "Neo.Test", _ => "Test.entity.xml").Emit().ToList();
        string File(string name) => files.Single(f => f.Path == name).Content;

        Assert.Contains("long RowVersion", File("TestDocDto.g.cs"));
        Assert.DoesNotContain("RowVersion", File("SaveTestDocRequest.g.cs"));
        Assert.Contains("new(\"row_version\", DbType.Int64)", File("TestProcedures.g.cs"));

        var repository = File("TestDocRepository.g.cs");
        Assert.Contains("UpdateAsync(int docId, SaveTestDocRequest request, long? rowVersion = null, DbTransaction? transaction = null", repository);
        Assert.Contains("DeleteAsync(int docId, long? rowVersion = null, DbTransaction? transaction = null", repository);
        Assert.Contains("[\"row_version\"] = rowVersion", repository);

        var api = File("TestDocApi.g.cs");
        Assert.Contains("NeoResults.From(await service.GetAsync(docId, ct), http, x => x.RowVersion)", api);
        Assert.Contains("NeoResults.SetETag(http, result.Value.RowVersion);", api);
        Assert.Contains("[FromHeader(Name = \"If-Match\")] string? ifMatch", api);
        Assert.Contains("NeoResults.TryParseIfMatch(ifMatch, out var version)", api);
        Assert.Contains("service.DeleteAsync(docId, version, ct)", api);
        Assert.Contains("StatusCodes.Status412PreconditionFailed", api);
    }

    [Fact]
    public void Entities_without_rowversion_are_unchanged()
    {
        var model = Model(Entities.Replace("""<Field id="3" name="row_version" type="rowversion" />""", ""));
        var update = new SqlServerEmitter(model, _ => "Test.entity.xml").Emit().Single(f => f.Path.EndsWith("uspTestUpdateDoc.g.sql", StringComparison.Ordinal)).Content;
        Assert.DoesNotContain("412", update);
        Assert.Contains("@ERROR_NOT_FOUND\t\tINT = 3;", update);

        var api = new CSharpEmitter(model, "Neo.Test", _ => "Test.entity.xml").Emit().Single(f => f.Path == "TestDocApi.g.cs").Content;
        Assert.DoesNotContain("If-Match", api);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", api);
    }
}
