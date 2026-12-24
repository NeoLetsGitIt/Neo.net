using Neo.Data.Procedures;

namespace Neo.Data.MySql;

/// <summary>
/// MySQL 저장 프로시저 호출 규칙: <c>CALL usp_config_get_server(@p_config_server_id)</c> (모든 입력을 순서대로, 없으면 NULL).
/// OUTPUT 은 결과 행의 열, 도메인 오류는 <c>SIGNAL SQLSTATE 'CF00n'</c>, 유니크 위반 1062 → Conflict(duplicate), 외래 키 위반 1451 · 1452 → Conflict(reference).
/// </summary>
public sealed class MySqlProcedureDialect : CallProcedureDialect
{
    public override DbProvider Provider => DbProvider.MySql;
}
