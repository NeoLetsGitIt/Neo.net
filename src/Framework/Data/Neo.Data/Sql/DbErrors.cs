using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Data.Sql;

/// <summary>예상된 DB 제약 위반의 종류.</summary>
public enum DbErrorKind
{
    /// <summary>예상된 위반이 아니다 — 예외를 그대로 던진다.</summary>
    None = 0,

    /// <summary>유니크 · 기본 키 위반.</summary>
    Duplicate,

    /// <summary>외래 키 위반 — 참조할 행이 없거나, 참조하는 행이 있어 지울 수 없다.</summary>
    Reference,

    /// <summary>CHECK 제약 위반.</summary>
    Check,
}

/// <summary>
/// 엔진마다의 제약 위반을 한 곳에서 가른다 — EF 저장소(EfStore)와 저장 프로시저 실행기(IProcedureDialect)가 같은 규칙 · 같은 오류를 쓴다.
/// 이 패키지는 DB 드라이버를 참조하지 않으므로 예외 형식의 이름과 오류 번호로 본다 (엔진 등록 없이 UseSqlServer 등을 직접 부른 앱에서도 동작한다).
/// <list type="table">
/// <item><term>PostgreSQL (SQLSTATE)</term><description>23505 · 23503 · 23514</description></item>
/// <item><term>SQL Server</term><description>2601 · 2627 / 547 (외래 키와 CHECK 의 번호가 같아 메시지로 가른다)</description></item>
/// <item><term>MySQL · MariaDB</term><description>1062 / 1451 · 1452 (예전 1216 · 1217) / 3819 (MariaDB 4025)</description></item>
/// <item><term>SQLite</term><description>2067 · 1555 / 787 · 1811 (RESTRICT 트리거, 메시지로 확인) / 275</description></item>
/// </list>
/// </summary>
public static class DbErrors
{
    private static readonly ConcurrentDictionary<(Type Type, string Property), PropertyInfo?> Properties = new();

    /// <summary>예외와 안쪽 예외들에서 처음 만나는 제약 위반의 종류.</summary>
    public static DbErrorKind Classify(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is DbException db && ClassifyOne(db) is var kind and not DbErrorKind.None) return kind;
        }

        return DbErrorKind.None;
    }

    /// <summary>
    /// 제약 위반이면 그 오류, 아니면 null: 유니크 → Conflict(duplicate), 외래 키 → Conflict(reference), CHECK → Validation(check, 400).
    /// </summary>
    public static Error? Translate(Exception? exception) => Classify(exception) switch
    {
        DbErrorKind.Duplicate => Duplicate(),
        DbErrorKind.Reference => Reference(),
        DbErrorKind.Check => Check(),
        _ => null,
    };

    public static Error Duplicate() => Error.Conflict("duplicate", NeoText.Get("neo.error.duplicate"));

    public static Error Reference() => Error.Conflict("reference", NeoText.Get("neo.error.reference"));

    public static Error Check() => new("check", NeoText.Get("neo.error.check"), ErrorType.Validation);

    private static DbErrorKind ClassifyOne(DbException exception)
    {
        switch (exception.SqlState)
        {
            case "23505": return DbErrorKind.Duplicate;
            case "23503": return DbErrorKind.Reference;
            case "23514": return DbErrorKind.Check;
        }

        return exception.GetType().Name switch
        {
            "SqlException" => Number(exception, "Number") switch
            {
                2601 or 2627 => DbErrorKind.Duplicate,
                // 제약 종류를 나타내는 낱말은 서버 언어가 바뀌어도 메시지에 그대로 남는다. 생성 SP 의 CATCH 도 같은 규칙으로 다시 던진다
                547 when Says(exception, "FOREIGN KEY") || Says(exception, "REFERENCE") => DbErrorKind.Reference,
                547 when Says(exception, "CHECK") => DbErrorKind.Check,
                _ => DbErrorKind.None,
            },
            "MySqlException" => Number(exception, "Number") switch
            {
                1062 => DbErrorKind.Duplicate,
                1451 or 1452 or 1216 or 1217 => DbErrorKind.Reference,
                3819 or 4025 => DbErrorKind.Check,
                _ => DbErrorKind.None,
            },
            "SqliteException" => Number(exception, "SqliteExtendedErrorCode") switch
            {
                2067 or 1555 => DbErrorKind.Duplicate,
                787 => DbErrorKind.Reference,
                // SQLite 는 ON DELETE RESTRICT 를 내부 트리거로 구현해 CONSTRAINT_TRIGGER(1811) 로 알린다
                1811 when Says(exception, "FOREIGN KEY") => DbErrorKind.Reference,
                275 => DbErrorKind.Check,
                _ => DbErrorKind.None,
            },
            _ => DbErrorKind.None,
        };
    }

    private static bool Says(DbException exception, string word) => exception.Message.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static int? Number(DbException exception, string property)
        => Properties.GetOrAdd((exception.GetType(), property), static key => key.Type.GetProperty(key.Property))?.GetValue(exception) is { } value
            && value.GetType().IsPrimitive
                ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
                : null;
}
