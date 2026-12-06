using Neo.Data.Sql;

namespace Neo.Samples.Common;

/// <summary>
/// 행을 지우기 전에 다른 테이블이 참조하는지 확인한다 (SQL Server). 외래 키 목록은 DB 메타데이터(sys.foreign_keys)에서 읽으므로
/// 참조 테이블을 코드에 적어 두지 않아도 된다. 판매·구매 이력이 있는 기존 행은 지울 수 없다고 미리 알려 주기 위한 것이다.
/// </summary>
public static class SqlReferences
{
    private const string ForeignKeysSql = """
        SELECT QUOTENAME(OBJECT_SCHEMA_NAME(fk.parent_object_id)) + '.' + QUOTENAME(OBJECT_NAME(fk.parent_object_id)) AS TableName,
               QUOTENAME(COL_NAME(fkc.parent_object_id, fkc.parent_column_id)) AS ColumnName
        FROM sys.foreign_keys fk
        JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
        WHERE fk.referenced_object_id = OBJECT_ID(@table)
          AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id) = 1
        """;

    /// <summary>table(예: "Production.Product")의 키 값 id 를 참조하는 행이 하나라도 있으면 그 테이블 이름을, 없으면 null 을 돌려준다.</summary>
    public static async Task<string?> FindReferenceAsync(this ISqlExecutor sql, string table, int id, CancellationToken cancellationToken = default)
    {
        var keys = await sql.QueryAsync<ForeignKey>(ForeignKeysSql, new { table }, cancellationToken: cancellationToken);
        foreach (var key in keys)
        {
            // 이름은 QUOTENAME 으로 감싼 메타데이터 값이라 그대로 넣어도 안전하다. 값(id)은 매개변수로 넘긴다.
            var found = await sql.ExecuteScalarAsync<int?>($"SELECT TOP (1) 1 FROM {key.TableName} WHERE {key.ColumnName} = @id", new { id }, cancellationToken: cancellationToken);
            if (found is not null) return key.TableName.Replace("[", string.Empty).Replace("]", string.Empty);
        }

        return null;
    }

    private sealed record ForeignKey(string TableName, string ColumnName);
}
