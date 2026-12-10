using System.Data;
using Neo.Core.Results;

namespace Neo.Data.Procedures;

/// <summary>
/// 엔진 중립 저장 프로시저 기술자 (docs/ENTITY_CODEGEN.md §9). 생성 코드가 <c>static readonly</c> 로 만든다.
/// 엔진별 실제 이름 · 파라미터 이름 · 호출 방식은 <see cref="IProcedureDialect"/> 가 정한다
/// (예: Domain "Config" + Name "GetServer" → SQL Server <c>[dbo].[uspConfigGetServer]</c>, PostgreSQL <c>usp_config_get_server</c>).
/// </summary>
/// <param name="Domain">도메인 이름 (PascalCase, 예: Config)</param>
/// <param name="Name">도메인 안의 논리 이름 (PascalCase, 예: GetServer)</param>
/// <param name="Schema">스키마 (SQL Server · PostgreSQL)</param>
/// <param name="Parameters">논리 파라미터 (snake_case 이름)</param>
/// <param name="Errors">RETURN 코드 / SQLSTATE → <see cref="Error"/> 규칙</param>
/// <param name="Subject">"찾을 수 없음" 메시지에 쓰는 대상 이름 (예: ConfigServer)</param>
public sealed record ProcedureCall(
    string Domain,
    string Name,
    string Schema,
    IReadOnlyList<ProcParam> Parameters,
    ErrorDomain Errors,
    string? Subject = null)
{
    /// <summary>엔진별로 이름이 규칙과 다를 때 (손으로 쓴 SP): 공급자 → 실제 이름.</summary>
    public IReadOnlyDictionary<DbProvider, string>? NameOverrides { get; init; }

    /// <summary>
    /// 엔진별로 OUTPUT 대신 결과 행 하나를 돌려주는 프로시저 (손으로 쓴 SP 의 <c>&lt;Engine result="row"&gt;</c>):
    /// 공급자 → (OUTPUT 논리 이름 → 결과 열 이름). 그 공급자에서는 행이 없으면 <see cref="ErrorType.NotFound"/> 다
    /// (SQL Server 의 <c>RETURN 3</c> 에 해당).
    /// </summary>
    public IReadOnlyDictionary<DbProvider, IReadOnlyDictionary<string, string>>? RowOutputs { get; init; }

    /// <summary>
    /// PostgreSQL · MySQL 의 실제 이름: <see cref="NameOverrides"/> 가 없으면 <c>usp_&lt;도메인&gt;_&lt;이름&gt;</c> (snake_case).
    /// 예: Config + GetServer → usp_config_get_server
    /// </summary>
    public string SnakeName(DbProvider provider)
        => NameOverrides?.TryGetValue(provider, out var name) == true
            ? name
            : $"usp_{ProcedureNames.ToSnake(Domain)}_{ProcedureNames.ToSnake(Name)}";

    public override string ToString() => $"{Domain}.{Name}";
}

public enum ProcParamDirection
{
    Input,
    Output,
    InputOutput,
}

/// <summary>논리 파라미터. <paramref name="Size"/> -1 = 최대 길이 (NVARCHAR(MAX) 등).</summary>
public sealed record ProcParam(
    string Name,
    DbType Type,
    ProcParamDirection Direction = ProcParamDirection.Input,
    int Size = 0,
    byte Precision = 0,
    byte Scale = 0);

/// <summary>도메인 오류 하나: 코드 n 의 종류와 메시지 키.</summary>
public sealed record DomainError(ErrorType Type, string Key);

/// <summary>
/// 도메인의 오류 코드 규칙. 0 성공 · 1 예외 · 2 잘못된 인자 · 3 데이터 없음 · 409 참조 위반 · 412 버전 불일치는 공통, 4~999 (409 · 412 제외) 는 도메인 정의.
/// PostgreSQL / MySQL 은 SQLSTATE <c>&lt;Prefix&gt;00n</c> 으로 같은 번호를 쓴다.
/// </summary>
public sealed record ErrorDomain(string Prefix, IReadOnlyDictionary<int, DomainError> Codes)
{
    public const int Success = 0;
    public const int Exception = 1;
    public const int InvalidParameter = 2;
    public const int NotFound = 3;

    /// <summary>행 버전(동시성 토큰)이 다르다 — HTTP 412 와 같은 수. SQLSTATE 는 &lt;Prefix&gt;412.</summary>
    public const int VersionMismatch = 412;

    /// <summary>
    /// 참조할 행이 없다 — 외래 키 위반과 같은 Conflict(<c>reference</c>, 409). 생성 SP 가 소유자 필드가 있는 부모를 로그인 사용자가 갖고 있지 않을 때 돌려준다.
    /// SQLSTATE 는 &lt;Prefix&gt;409.
    /// </summary>
    public const int ReferenceViolation = 409;

    public static ErrorDomain Empty(string prefix) => new(prefix, new Dictionary<int, DomainError>());
}

/// <summary>
/// 호출 인자 (논리 이름 → 값). 키가 없는 입력 파라미터는 보내지 않아 SP 의 기본값이 쓰인다.
/// 호출이 끝나면 OUTPUT 파라미터 값이 같은 이름으로 채워진다.
/// </summary>
public sealed class ProcArgs : Dictionary<string, object?>
{
    public ProcArgs() : base(StringComparer.Ordinal)
    {
    }

    /// <summary>OUTPUT 값 등을 읽는다. 없거나 NULL 이면 default.</summary>
    public T? Get<T>(string name)
    {
        if (!TryGetValue(name, out var value) || value is null) return default;
        if (value is T typed) return typed;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>호출 옵션: 연결 이름 (여러 DB), 이미 열린 트랜잭션 (<c>ISqlExecutor.InTransactionAsync</c> 안에서 부를 때).</summary>
public sealed record ProcOptions(string? ConnectionName = null, System.Data.Common.DbTransaction? Transaction = null)
{
    public static readonly ProcOptions Default = new();
}
