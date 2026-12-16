using Neo.CodeGen;
using Neo.CodeGen.Emit;
using Neo.CodeGen.Locking;
using Neo.CodeGen.Validation;

// neo-codegen — 엔티티 정의(XML) 기반 코드 생성기 (docs/ENTITY_CODEGEN.md, tools/Neo.CodeGen/README.md)

Console.OutputEncoding = System.Text.Encoding.UTF8;

const string Usage = """
    사용법:
      neo-codegen validate <모델폴더> [--allow-drop] [--quiet]          검사만
      neo-codegen generate <모델폴더> [--allow-drop] [--quiet] [--check] 검사 → 생성 → model.lock.json 갱신
      neo-codegen lock     <모델폴더> [--allow-drop]                     검사 후 model.lock.json 만 갱신
      neo-codegen protocol <스키마.json> [--check]                      월드 패킷 스키마 → C# · TS 직렬화 코드 (docs/MMORPG_SERVER_DESIGN.md §5)

      --allow-drop   엔티티 · 필드 삭제(데이터 손실)를 허용한다
      --check        파일을 쓰지 않고, 생성 결과가 디스크와 다르면 실패한다 (CI 용)
      --quiet        info 진단을 출력하지 않는다
    """;

if (args.Length < 2 || args[0] is "-h" or "--help")
{
    Console.WriteLine(Usage);
    return args.Length == 0 || args[0] is "-h" or "--help" ? 0 : 2;
}

var command = args[0];
if (command == "protocol")
{
    var rest = args.Skip(2).ToList();
    if (rest.Any(a => a != "--check"))
    {
        Console.Error.WriteLine($"알 수 없는 옵션: {string.Join(", ", rest.Where(a => a != "--check"))}");
        return 2;
    }

    return Neo.CodeGen.Protocol.ProtocolGenerator.Run(Path.GetFullPath(args[1]), check: rest.Contains("--check"));
}

var modelDirectory = Path.GetFullPath(args[1]);
var options = args.Skip(2).ToHashSet(StringComparer.Ordinal);
var unknown = options.Except(["--allow-drop", "--quiet", "--check"]).ToList();
if (command is not ("validate" or "generate" or "lock") || unknown.Count > 0 || (options.Contains("--check") && command != "generate"))
{
    Console.Error.WriteLine(unknown.Count > 0 ? $"알 수 없는 옵션: {string.Join(", ", unknown)}" : $"알 수 없는 명령 또는 조합: {string.Join(' ', args)}");
    Console.Error.WriteLine(Usage);
    return 2;
}

var result = Pipeline.Analyze(modelDirectory, allowDrop: options.Contains("--allow-drop"));
var quiet = options.Contains("--quiet");
var check = options.Contains("--check");

IReadOnlyList<FileChange> fileChanges = [];
if (command == "generate" && !result.Diagnostics.HasErrors)
    fileChanges = new Generator(result).Run(check, result.Diagnostics);

foreach (var diagnostic in result.Diagnostics.Items.Where(x => !quiet || x.Severity != Severity.Info))
{
    var writer = diagnostic.Severity == Severity.Error ? Console.Error : Console.Out;
    writer.WriteLine(diagnostic);
}

var errors = result.Diagnostics.Items.Count(x => x.Severity == Severity.Error);
var warnings = result.Diagnostics.Items.Count(x => x.Severity == Severity.Warning);
Console.WriteLine($"{(errors == 0 ? "통과" : "실패")}: 도메인 {result.Model.Domains.Count}, 엔티티 {result.Model.Entities.Count()} — 오류 {errors}, 경고 {warnings}");
if (errors > 0) return 1;

switch (command)
{
    case "lock":
        ModelLock.From(result.Model, result.Lock).Save(modelDirectory);
        Console.WriteLine($"{ModelLock.FileName} 을 갱신했습니다 (변경 {result.Changes.Count}건).");
        break;

    case "generate":
        foreach (var change in fileChanges)
        {
            var mark = change.Kind switch { FileChangeKind.Added => "+", FileChangeKind.Removed => "-", _ => "~" };
            Console.WriteLine($"  {mark} {Path.GetRelativePath(Environment.CurrentDirectory, change.FullPath)}");
        }
        if (check)
        {
            if (fileChanges.Count > 0)
            {
                Console.Error.WriteLine($"생성 결과가 디스크와 다릅니다 ({fileChanges.Count}개). neo-codegen generate 로 다시 생성하고 커밋하세요.");
                return 1;
            }
            Console.WriteLine("생성 결과가 디스크와 같습니다.");
        }
        else
        {
            Console.WriteLine(fileChanges.Count == 0 ? "바뀐 파일이 없습니다." : $"파일 {fileChanges.Count}개를 갱신했습니다.");
        }
        break;
}

return 0;
