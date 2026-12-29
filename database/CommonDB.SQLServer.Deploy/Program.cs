// CommonDB SQL Server 배포 (DacFx — Visual Studio SSDT 게시와 같은 엔진, SSDT 없이 실행된다)
//   CommonDB.SQLServer.sqlproj 의 Build 항목으로 모델(dacpac)을 만들고 대상 DB 와 비교해 차이만 적용한다.
//
// 사용:  dotnet run -- "<연결 문자열>" [--list]
//        연결 문자열을 생략하면 환경 변수 COMMONDB_MSSQL 을 쓴다. DB 이름(Database=...)이 꼭 있어야 한다.
//        --list    : 바뀔 내용만 보여 주고 아무것도 바꾸지 않는다.
//        --publish : 게시할 때 자동 배포 (연결 문자열은 사용자 비밀, 없으면 건너뜀)
//
// 데이터가 사라질 수 있는 변경은 막고(BlockOnPossibleDataLoss), 프로젝트에 없는 테이블·프로시저는 지우지 않는다.
// 이미 있는 DB 의 옵션(복구 모델 등)과 정렬은 건드리지 않는다.
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Model;

var connectionString = DeployOptions.Resolve(args, "COMMONDB_MSSQL",
    "Server=localhost;Database=CommonDB;Integrated Security=true;TrustServerCertificate=true", out var exitCode);
if (connectionString is null) return exitCode;

var target = new SqlConnectionStringBuilder(connectionString);
var database = target.InitialCatalog;
if (string.IsNullOrWhiteSpace(database) || database.ToLowerInvariant() is "master" or "model" or "msdb" or "tempdb")
{
    Console.Error.WriteLine("연결 문자열에 배포할 DB 이름이 필요합니다 (Database=CommonDB). 시스템 DB 에는 배포하지 않습니다.");
    return 2;
}

try
{
    using var stream = new MemoryStream();
    BuildPackage(Path.Combine(AppContext.BaseDirectory, "source"), stream);
    stream.Position = 0;
    using var package = DacPackage.Load(stream);

    target.InitialCatalog = "master";
    var isNew = !Exists(target.ConnectionString, database);
    var services = new DacServices(target.ConnectionString);
    var options = new DacDeployOptions
    {
        BlockOnPossibleDataLoss = true,
        DropObjectsNotInSource = false,
        IncludeTransactionalScripts = true, // 중간에 실패하면 되돌린다
        DisableAndReenableDdlTriggers = false, // 끄고 켜는 방식은 실패하면 trLogDatabaseDDL 이 꺼진 채로 남는다
        IgnorePermissions = false,          // DbaReader · DbaOperator 의 GRANT 도 배포한다
        DropPermissionsNotInSource = false,
        DropRoleMembersNotInSource = false,
        ScriptDatabaseOptions = false,      // 새 DB 의 옵션은 서버 기본값(model)을 따른다
        ScriptDatabaseCollation = isNew,
    };

    if (args.Contains("--list", StringComparer.OrdinalIgnoreCase))
    {
        Console.WriteLine(isNew ? $"== {database} (새로 만듦)" : $"== {database} (바뀔 내용)");
        var report = XDocument.Parse(services.GenerateDeployReport(package, database, options));
        foreach (var alert in report.Descendants().Where(e => e.Name.LocalName == "Issue"))
            Console.WriteLine($"  주의: {alert.Attribute("Value")?.Value}");
        foreach (var item in report.Descendants().Where(e => e.Name.LocalName == "Item"))
            Console.WriteLine($"  {item.Parent?.Attribute("Name")?.Value}: {item.Attribute("Value")?.Value}");
        return 0;
    }

    services.Message += (_, e) => Console.WriteLine(e.Message.Message);
    services.Deploy(package, database, upgradeExisting: true, options);
}
catch (Exception e) when (e is DacServicesException or DacModelException or SqlException or InvalidDataException)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.Error.WriteLine($"실패: {e.Message}");
    if (e.InnerException is { } inner) Console.Error.WriteLine(inner.Message);
    Console.ResetColor();
    return 1;
}

Console.ForegroundColor = ConsoleColor.Green;
Console.WriteLine("완료");
Console.ResetColor();
return 0;

static bool Exists(string master, string database)
{
    using var connection = new SqlConnection(master);
    connection.Open();
    using var command = new SqlCommand("SELECT DB_ID(@name)", connection);
    command.Parameters.AddWithValue("@name", database);
    return command.ExecuteScalar() is not DBNull;
}

static void BuildPackage(string source, Stream output)
{
    var project = XDocument.Load(Path.Combine(source, "CommonDB.SQLServer.sqlproj"));
    var ns = project.Root!.Name.Namespace;
    using var model = new TSqlModel(SqlServerVersion.Sql160, new TSqlModelOptions
    {
        Collation = project.Descendants(ns + "DefaultCollation").First().Value,
    });

    foreach (var build in project.Descendants(ns + "Build"))
    {
        var relative = build.Attribute("Include")!.Value;
        var text = File.ReadAllText(Path.Combine(source, relative.Replace('\\', Path.DirectorySeparatorChar)));
        if (relative.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase))
        {
            var name = build.Element(ns + "XMLSchemaCollectionName")?.Value ?? Path.GetFileNameWithoutExtension(relative);
            text = $"CREATE XML SCHEMA COLLECTION [dbo].[{name}] AS N'{text.Replace("'", "''")}'";
        }
        model.AddOrUpdateObjects(text, relative + ".sql", new TSqlObjectOptions());
    }

    var errors = model.Validate().Where(m => m.MessageType == DacMessageType.Error).ToList();
    if (errors.Count > 0)
        throw new InvalidDataException("SQL 원본에 오류가 있습니다." + Environment.NewLine + string.Join(Environment.NewLine, errors));

    DacPackageExtensions.BuildPackage(output, model, new PackageMetadata { Name = "CommonDB", Version = "1.0.0.0" });
}
