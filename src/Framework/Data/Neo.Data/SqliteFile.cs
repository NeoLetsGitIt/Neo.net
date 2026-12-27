using System.Data.Common;

namespace Neo.Data;

/// <summary>파일 SQLite (서버 한 대짜리 작은 앱 · 샘플)의 연결 문자열.</summary>
public static class SqliteFile
{
    /// <summary>
    /// 연결 풀은 끈다 — 같은 행에 동시 쓰기가 몰릴 때의 SQLite 풀 문제 (ARCHITECTURE §5.6). 잠긴 파일은 30초까지 기다린다.
    /// </summary>
    /// <param name="path">DB 파일. 상대 경로면 <paramref name="basePath"/> (앱의 ContentRootPath) 아래.</param>
    public static string ConnectionString(string path, string basePath)
        => new DbConnectionStringBuilder { ["Data Source"] = Path.Combine(basePath, path), ["Pooling"] = false, ["Default Timeout"] = 30 }.ConnectionString;
}
