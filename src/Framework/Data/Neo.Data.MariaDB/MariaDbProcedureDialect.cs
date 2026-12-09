using System.Data.Common;
using MySqlConnector;
using Neo.Data.Procedures;

namespace Neo.Data.MariaDB;

/// <summary>
/// MariaDB 저장 프로시저 호출 규칙 (MySQL 과 같다): <c>CALL usp_config_get_server(@p_config_server_id)</c>.
/// OUTPUT 은 결과 행의 열, 도메인 오류는 <c>SIGNAL SQLSTATE 'CF00n'</c>, 유니크 위반 1062 → Conflict(duplicate), 외래 키 위반 1451 · 1452 → Conflict(reference).
/// </summary>
public sealed class MariaDbProcedureDialect : CallProcedureDialect
{
    public override DbProvider Provider => DbProvider.MariaDb;

    protected override bool IsDuplicate(DbException exception) => exception is MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry };

    protected override bool IsReferenceViolation(DbException exception) => exception is MySqlException
    {
        ErrorCode: MySqlErrorCode.RowIsReferenced2 or MySqlErrorCode.NoReferencedRow2 or MySqlErrorCode.RowIsReferenced or MySqlErrorCode.NoReferencedRow,
    };
}
