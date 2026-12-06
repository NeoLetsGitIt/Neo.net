namespace Neo.Data;

/// <summary>저장소 종류. 서비스는 설정(Neo:Database:Provider)만 바꿔 저장소를 교체할 수 있다.</summary>
public enum DbProvider
{
    /// <summary>EF Core + SQLite 메모리 DB. 관계형 동작(트랜잭션/SQL)을 그대로 쓰는 개발·테스트용 메모리 DB.</summary>
    SqliteMemory = 0,

    /// <summary>ConcurrentDictionary 기반 순수 메모리 저장소. 가장 가볍고 빠르다.</summary>
    InMemory = 1,

    SqlServer = 2,

    MariaDb = 3,

    /// <summary>JSON 파일 저장소.</summary>
    JsonFile = 4,

    /// <summary>XML 파일 저장소 (public setter 를 가진 POCO 만 지원).</summary>
    XmlFile = 5,

    PostgreSql = 6,

    MySql = 7,
}

public enum DatabaseInitializeMode
{
    None = 0,
    EnsureCreated = 1,
    Migrate = 2,
}

/// <summary>appsettings.json 의 "Neo:Database" 섹션.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Neo:Database";

    public DbProvider Provider { get; set; } = DbProvider.SqliteMemory;

    public string? ConnectionString { get; set; }

    /// <summary>MariaDB·MySQL 서버 버전 (예: MariaDB "10.11", MySQL "8.4"). 없으면 공급자 기본값.</summary>
    public string? ServerVersion { get; set; }

    /// <summary>SQLite 메모리 DB 이름.</summary>
    public string DatabaseName { get; set; } = "NeoMemoryDb";

    /// <summary>파일 저장소 루트 경로.</summary>
    public string FilePath { get; set; } = "App_Data";

    public DatabaseInitializeMode InitializeMode { get; set; } = DatabaseInitializeMode.None;

    /// <summary>초기 데이터 투입 여부.</summary>
    public bool Seed { get; set; }
}

public static class DbConnectionNames
{
    public const string Default = "Default";
}
