using System.Security.Cryptography;
using System.Text;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Emit;

/// <summary>
/// 스키마 버전 (docs/ENTITY_CODEGEN.md §10.2): 엔진마다 생성한 DB 객체(테이블 · CRUD) 스크립트의 해시를
/// DB 쪽 프로시저(결과 열 <c>schema_version</c>)와 C# 상수(<c>&lt;도메인&gt;Schema.Version</c>)에 함께 넣는다.
/// 런타임(Neo.Data <c>SchemaVersionCheckService</c>)이 시작할 때 비교한다.
/// </summary>
public static class SchemaVersionEmitter
{
    /// <summary>ProcedureCall 의 논리 이름 → usp&lt;도메인&gt;SchemaVersion / usp_&lt;도메인&gt;_schema_version.</summary>
    public const string ProcName = "SchemaVersion";

    public const string Column = "schema_version";

    /// <summary>파일 경로 · 내용(줄 끝 LF)의 SHA-256 앞 16자리 (소문자 16진수). 경로 순서와 무관하다.</summary>
    public static string Hash(IEnumerable<GeneratedFile> files)
    {
        var text = new StringBuilder();
        foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
            text.Append(file.Path).Append('\n').Append(file.Content.Replace("\r\n", "\n")).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    private static string Summary(DomainDef d) =>
        $"-- [{d.Name}] 스키마 버전 — 이 엔진용으로 생성한 테이블 · CRUD 스크립트의 해시. 패키지의 {d.Name}Schema.Version 과 비교한다 (docs/ENTITY_CODEGEN.md §10.2)";

    public static GeneratedFile SqlServer(DomainDef d, string hash, string source)
    {
        var name = $"usp{d.Name}{ProcName}";
        var content = $"""
            {GeneratedText.SqlHeader(source, null)}
            {Summary(d)}
            CREATE PROCEDURE [{d.Schema}].[{name}]
            AS
            BEGIN
            	SET NOCOUNT ON;

            	SELECT CAST('{hash}' AS VARCHAR(32)) AS [{Column}];
            	RETURN 0;
            END
            """;
        return new(Emit.SqlServer.SqlServerEmitter.OutputName, $"{name}.g.sql", GeneratedText.Normalize(content));
    }

    public static GeneratedFile PostgreSql(DomainDef d, string hash, string source)
    {
        var name = Name(d);
        var content = $"""
            {GeneratedText.SqlHeader(source, null)}
            {Summary(d)}
            DROP FUNCTION IF EXISTS {name};

            CREATE FUNCTION {name}()
            RETURNS TABLE ({Column} text)
            LANGUAGE sql IMMUTABLE
            AS $$
              SELECT '{hash}'::text;
            $$;
            """;
        return new(Emit.PostgreSql.PostgreSqlEmitter.OutputName, $"{name}.g.sql", GeneratedText.Normalize(content));
    }

    public static GeneratedFile MySql(DomainDef d, string hash, string source, Engine engine)
    {
        var name = Name(d);
        var mariaDb = engine == Engine.MariaDb;
        var body = $"""
            {(mariaDb ? "CREATE OR REPLACE" : "CREATE")} PROCEDURE {name}()
            BEGIN
              SELECT CAST('{hash}' AS CHAR(32)) AS {Column};
            END //
            DELIMITER ;
            """;
        // MySqlEmitter 와 같은 모양: MySQL 은 DROP 후 CREATE, MariaDB 는 DELIMITER 를 먼저 (머리말 주석도 한 문장으로 보낸다)
        var content = mariaDb
            ? $"DELIMITER //\n{GeneratedText.SqlHeader(source, null)}\n{Summary(d)}\n{body}"
            : $"{GeneratedText.SqlHeader(source, null)}\n{Summary(d)}\nDROP PROCEDURE IF EXISTS {name};\n\nDELIMITER //\n{body}";
        var output = mariaDb ? Emit.MySql.MySqlEmitter.MariaDbOutput : Emit.MySql.MySqlEmitter.MySqlOutput;
        return new(output, $"{name}.g.sql", GeneratedText.Normalize(content));
    }

    private static string Name(DomainDef d) => SnakeSql.Procedure($"usp{d.Name}{ProcName}");   // usp_config_schema_version (ProcedureCall.SnakeName 과 같다)
}
