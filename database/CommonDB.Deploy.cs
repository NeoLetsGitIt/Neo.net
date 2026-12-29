using System.Data.Common;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;

/// <summary>배포 도구 공통: 연결 문자열 고르기 (CommonDB.Deploy.targets 가 각 프로젝트에 넣는다).</summary>
internal static class DeployOptions
{
    /// <summary>사용자 비밀(secrets.json)의 키.</summary>
    public const string SecretKey = "ConnectionString";

    /// <summary>
    /// 연결 문자열을 고른다. null 이면 <paramref name="exitCode"/> 로 끝낸다.
    ///   --publish (게시가 부름) : 이 PC 의 사용자 비밀만 본다. 없으면 건너뛴다 (0).
    ///   그 밖                   : 인자 → 환경 변수. 없으면 오류 (2). 사용자 비밀은 보지 않는다 (F5 로 배포되지 않게).
    /// </summary>
    public static string? Resolve(string[] args, string variable, string example, out int exitCode)
    {
        exitCode = 0;
        if (args.Contains("--publish", StringComparer.OrdinalIgnoreCase))
        {
            // MSBuild 가 UTF-8 로 읽는다. Console.OutputEncoding 은 콘솔 코드 페이지까지 바꾸므로 쓰지 않는다.
            Console.SetOut(Utf8(Console.OpenStandardOutput()));
            Console.SetError(Utf8(Console.OpenStandardError()));

            var assembly = Assembly.GetExecutingAssembly();
            var name = assembly.GetName().Name;
            var secret = new ConfigurationBuilder().AddUserSecrets(assembly, optional: true).Build()[SecretKey];
            if (string.IsNullOrWhiteSpace(secret))
            {
                Console.WriteLine($"[{name}] 연결 문자열이 설정되지 않아 DB 배포를 건너뜁니다.");
                Console.WriteLine($"  설정: 프로젝트 폴더에서  dotnet user-secrets set {SecretKey} \"{example}\"");
                return null;
            }

            Console.WriteLine($"[{name}] DB 배포 시작: {Describe(secret)}");
            return secret;
        }

        var value = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
                    ?? Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(value)) return value;

        Console.Error.WriteLine($"연결 문자열이 필요합니다 (인자 또는 환경 변수 {variable}).");
        Console.Error.WriteLine($"  예) {example}");
        exitCode = 2;
        return null;
    }

    /// <summary>서버와 DB 이름만 (암호는 보이지 않는다).</summary>
    private static string Describe(string connectionString)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        return $"서버 {Find("Host", "Server", "Data Source", "DataSource", "Address")}, DB {Find("Database", "Initial Catalog", "DB")}";

        string Find(params string[] keys) =>
            keys.Select(k => builder.TryGetValue(k, out var v) ? v.ToString() : null).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "(기본값)";
    }

    private static StreamWriter Utf8(Stream stream) => new(stream, new UTF8Encoding(false)) { AutoFlush = true };
}
