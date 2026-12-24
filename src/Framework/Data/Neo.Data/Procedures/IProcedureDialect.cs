using System.Data.Common;
using Neo.Core.Results;
using Neo.Data.Sql;

namespace Neo.Data.Procedures;

/// <summary>
/// 엔진별 저장 프로시저 호출 규칙 (docs/ENTITY_CODEGEN.md §9). 각 <c>Neo.Data.&lt;엔진&gt;</c> 의 연결 등록 메서드가 함께 등록한다.
/// 생성 코드는 엔진을 모른다 — <see cref="IProcedureExecutor"/> 가 연결의 공급자에 맞는 dialect 를 고른다.
/// </summary>
public interface IProcedureDialect
{
    DbProvider Provider { get; }

    /// <summary>
    /// OUTPUT 값을 첫 결과 행의 같은 이름 열에서 읽는지 (PostgreSQL 함수 · MySQL 프로시저 — 결과 행으로 돌려준다).
    /// false 면 <see cref="Complete"/> 가 OUTPUT 파라미터에서 읽는다 (SQL Server).
    /// </summary>
    bool OutputsInRow { get; }

    /// <summary>명령 텍스트 · 종류 · 파라미터를 채운다. <paramref name="args"/> 에 키가 없는 입력 파라미터는 기본값을 쓰게 한다.</summary>
    void Prepare(DbCommand command, ProcedureCall call, ProcArgs args);

    /// <summary>
    /// 실행이 끝난 뒤 (결과 행을 모두 읽고 reader 를 닫은 뒤) 결과 코드를 읽고 OUTPUT 값을 <paramref name="args"/> 에 채운다.
    /// 결과 코드가 없는 엔진은 <see cref="ErrorDomain.Success"/> 를 돌려준다 (오류는 예외로 온다 — <see cref="Raised"/>).
    /// </summary>
    int Complete(DbCommand command, ProcedureCall call, ProcArgs args);

    /// <summary>예상된 DB 예외(유니크 · 외래 키 · CHECK 위반)를 <see cref="Error"/> 로 바꾼다. 모르는 예외는 null. 규칙은 모든 엔진이 <see cref="DbErrors"/> 하나를 쓴다.</summary>
    Error? Translate(DbException exception, ProcedureCall call) => DbErrors.Translate(exception);

    /// <summary>
    /// 프로시저가 스스로 알린 결과 코드 (코드 0 이 아닐 때만). 아니면 null — 실행기가 예외를 그대로 던진다.
    /// SQL Server: 사용자 메시지(RAISERROR)만 담긴 예외 뒤의 RETURN 값 (<c>RAISERROR(…, 16, 1); RETURN 3;</c>).
    /// PostgreSQL · MySQL: SQLSTATE <c>&lt;접두어&gt;00n</c> (<c>RAISE … ERRCODE 'CF003'</c> / <c>SIGNAL SQLSTATE 'CF003'</c>).
    /// </summary>
    RaisedCode? Raised(DbException exception, DbCommand command, ProcedureCall call, ProcArgs args);

    /// <summary>Debug 로그용: 실제로 실행되는 호출 (값은 넣지 않는다 — 비밀이 섞일 수 있다).</summary>
    string Describe(DbCommand command);
}

/// <summary>프로시저가 알린 결과 코드와 (있으면) 메시지. 코드 2(잘못된 인자)는 메시지가 오류 문구가 된다.</summary>
public readonly record struct RaisedCode(int Code, string? Message);
