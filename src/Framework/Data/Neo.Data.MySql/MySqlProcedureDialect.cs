using System.Data.Common;
using MySqlConnector;
using Neo.Data.Procedures;

namespace Neo.Data.MySql;

/// <summary>
/// MySQL 저장 프로시저 호출 규칙: <c>CALL usp_config_get_server(@p_config_server_id)</c> (모든 입력을 순서대로, 없으면 NULL).
/// OUTPUT 은 결과 행의 열, 도메인 오류는 <c>SIGNAL SQLSTATE 'CF00n'</c>, 유니크 위반 1062 → Conflict(duplicate), 외래 키 위반 1451 · 1452 → Conflict(reference).
/// </summary>
public sealed class MySqlProcedureDialect : CallProcedureDialect
{
    public override DbProvider Provider => DbProvider.MySql;

    protected override bool IsDuplicate(DbException exception) => exception is MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry };

    protected override bool IsReferenceViolation(DbException exception) => exception is MySqlException
    {
        ErrorCode: MySqlErrorCode.RowIsReferenced2 or MySqlErrorCode.NoReferencedRow2 or MySqlErrorCode.RowIsReferenced or MySqlErrorCode.NoReferencedRow,
    };

    /// <summary>CHECK 제약 위반: MySQL 3819 (ER_CHECK_CONSTRAINT_VIOLATED) · MariaDB 4025 (ER_CONSTRAINT_FAILED).</summary>
    protected override bool IsCheckViolation(DbException exception) => exception is MySqlException { Number: 3819 or 4025 };
}
