using Microsoft.Data.Sqlite;

namespace Neo.Data.InMemory;

/// <summary>
/// 공유 캐시 SQLite 메모리 DB. 연결이 모두 닫히면 DB 가 사라지므로 keep-alive 연결을 유지한다.
/// 같은 이름을 쓰는 모든 연결(EF/Dapper)이 같은 DB 를 공유한다.
/// </summary>
public sealed class SqliteMemoryDatabase : IDisposable
{
    private readonly SqliteConnection _keepAlive;

    public SqliteMemoryDatabase(string databaseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        DatabaseName = databaseName;
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databaseName,
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
        }.ToString();

        _keepAlive = new SqliteConnection(ConnectionString);
        _keepAlive.Open();
    }

    public string DatabaseName { get; }

    public string ConnectionString { get; }

    public void Dispose() => _keepAlive.Dispose();
}
