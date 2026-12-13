using System.Text;
using System.Text.RegularExpressions;
using Neo.CodeGen.Emit.CSharp;
using Neo.CodeGen.Emit.MySql;
using Neo.CodeGen.Emit.PostgreSql;
using Neo.CodeGen.Emit.SqlServer;
using Neo.CodeGen.Loading;
using Neo.CodeGen.Locking;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Emit;

public enum FileChangeKind
{
    Added,
    Changed,
    Removed,
}

public sealed record FileChange(FileChangeKind Kind, string FullPath);

/// <summary>
/// 생성 결과를 디스크와 맞춘다. 출력 폴더(Generated)는 생성기 소유 — 만들지 않게 된 *.g.* 파일은 지운다.
/// check 모드는 쓰지 않고 차이만 보고한다 (CI: 정의와 생성 결과가 어긋나면 실패).
/// </summary>
public sealed class Generator(PipelineResult analysis, DateTime? now = null)
{
    /// <summary>이름 변경 기록(.refactorlog · 마이그레이션 파일 이름)에 쓰는 시각 — 한 번 실행하는 동안 같다.</summary>
    private readonly DateTime _now = now ?? DateTime.UtcNow;

    public IReadOnlyList<FileChange> Run(bool check, DiagnosticBag d)
    {
        // 쓰기 전에 한 번 확인만 해 본다 — 중간에 오류가 나면 일부만 쓰인 상태가 되지 않게
        if (!check)
        {
            var probe = new DiagnosticBag();
            RunCore(check: true, probe);
            if (probe.HasErrors)
            {
                d.AddRange(probe.Items);
                return [];
            }
        }
        return RunCore(check, d);
    }

    private IReadOnlyList<FileChange> RunCore(bool check, DiagnosticBag d)
    {
        var config = analysis.Config ?? throw new InvalidOperationException("설정(neo-codegen.json)이 없습니다.");
        var modelDirectory = analysis.ModelDirectory;
        var root = config.ResolveRoot(modelDirectory);
        var changes = new List<FileChange>();

        string SourceOf(SourceLocation location)
            => Path.GetRelativePath(root, Path.GetFullPath(location.File)).Replace('\\', '/');

        // 잠금 파일 대비 이름 변경 (id 같고 이름 다름) — 엔진마다 데이터를 보존하는 rename 으로 기록한다 (§10.1)
        var renames = RenameEmitter.From(analysis.Model, analysis.Changes);
        var lockPath = Path.Combine(modelDirectory, ModelLock.FileName);
        var lockSeed = File.Exists(lockPath) ? File.ReadAllText(lockPath) : "";
        var modelSource = Path.GetRelativePath(root, modelDirectory).Replace('\\', '/');   // model/CommonDB/Config

        // 엔진 → 스키마 버전 (그 엔진용 생성 DB 스크립트의 해시, §10.2) — C# 의 <도메인>Schema.Version 으로 간다
        var schemaVersions = new Dictionary<Engine, string>();

        // ── SQL Server ──
        if (config.ResolveOutput(modelDirectory, SqlServerEmitter.OutputName) is { } sqlDirectory)
        {
            var files = new SqlServerEmitter(analysis.Model, SourceOf).Emit().ToList();
            var hash = SchemaVersionEmitter.Hash(files);
            schemaVersions[Engine.SqlServer] = hash;
            files.AddRange(analysis.Model.Domains.Select(x => SchemaVersionEmitter.SqlServer(x, hash, SourceOf(x.Location))));
            changes.AddRange(Sync(sqlDirectory, files, "*.g.sql", check));

            if (config.ResolveOutput(modelDirectory, "sqlserverProject") is { } projectPath)
            {
                string? newRefactorLog = null;
                if (renames.Count > 0)
                    changes.AddRange(WriteRefactorLog(projectPath, renames, lockSeed, check, d, out newRefactorLog));
                changes.AddRange(UpdateProject(projectPath, sqlDirectory, files, check, d, newRefactorLog));
            }
        }

        // ── PostgreSQL · MySQL · MariaDB: schema/ (Atlas 비교 기준) + programmable/ (DbUp) 안의 *.g.sql 만 생성기 소유 ──
        foreach (var (outputName, engine, emit) in new (string, Engine, Func<(IReadOnlyList<GeneratedFile>, IReadOnlyList<GeneratedFile>)>)[]
        {
            (PostgreSqlEmitter.OutputName, Engine.PostgreSql, () => new PostgreSqlEmitter(analysis.Model, SourceOf).Emit()),
            (MySqlEmitter.MySqlOutput, Engine.MySql, () => new MySqlEmitter(analysis.Model, SourceOf, Engine.MySql).Emit()),
            (MySqlEmitter.MariaDbOutput, Engine.MariaDb, () => new MySqlEmitter(analysis.Model, SourceOf, Engine.MariaDb).Emit()),
        })
        {
            if (config.ResolveOutput(modelDirectory, outputName) is not { } engineRoot) continue;
            var (schema, generated) = emit();
            var hash = SchemaVersionEmitter.Hash([.. schema.Select(f => f with { Path = "schema/" + f.Path }), .. generated.Select(f => f with { Path = "programmable/" + f.Path })]);
            schemaVersions[engine] = hash;
            var programmable = generated.Concat(analysis.Model.Domains.Select(x => engine == Engine.PostgreSql
                ? SchemaVersionEmitter.PostgreSql(x, hash, SourceOf(x.Location))
                : SchemaVersionEmitter.MySql(x, hash, SourceOf(x.Location), engine))).ToList();
            if (renames.Count > 0)
                changes.AddRange(WriteRenameMigration(Path.Combine(engineRoot, "migrations"), RenameEmitter.Migration(engine, renames, modelSource), check));
            changes.AddRange(Sync(Path.Combine(engineRoot, "schema"), schema, "*.g.sql", check, GeneratedText.Utf8));
            changes.AddRange(Sync(Path.Combine(engineRoot, "programmable"), programmable, "*.g.sql", check, GeneratedText.Utf8));
            ReportMissingProcedures(outputName, Path.Combine(engineRoot, "programmable"), d);
        }

        // ── C# (package: contracts · core · web / service: contracts · application · infrastructure · web) ──
        var csharpOutputs = CSharpEmitter.Outputs(config.Layout)
            .Select(name => (Name: name, Directory: config.ResolveOutput(modelDirectory, name)))
            .Where(o => o.Directory is not null)
            .ToList();
        if (csharpOutputs.Count > 0)
        {
            var files = new CSharpEmitter(analysis.Model, config.Namespace, SourceOf, analysis.Signatures, schemaVersions, config.Layout, config.IsEf).Emit().ToList();
            foreach (var (name, directory) in csharpOutputs)
                changes.AddRange(Sync(directory!, [.. files.Where(f => f.Output == name)], "*.g.cs", check));
        }

        // ── C# API 클라이언트 (선택, §11.6): Neo.Client 기반 <엔티티>ApiClient + 소스 생성 JSON 컨텍스트 ──
        if (config.ResolveOutput(modelDirectory, CSharpEmitter.ClientOutput) is { } clientDirectory)
        {
            var emitter = new CSharpEmitter(analysis.Model, config.Namespace, SourceOf, analysis.Signatures, schemaVersions, config.Layout, config.IsEf);
            foreach (var (entity, field) in emitter.NetStandardIncompatibleFields())
                d.Warning(Codes.ClientRule,
                    $"{entity.Name}.{field.Name} 은 date(DateOnly) 라 Contracts 를 netstandard2.1(Unity)로 빌드할 수 없습니다 — Unity 에서 쓰려면 datetime 으로 바꾸거나, 클라이언트 · Contracts 를 net8.0 이상만 대상으로 하세요.",
                    field.Location);
            changes.AddRange(Sync(clientDirectory, [.. emitter.EmitClient()], "*.g.cs", check));
        }

        // ── TS API 클라이언트 (선택, §11.7): @neo/game-client 기반 <엔티티>Api + 형식 (도메인마다 <도메인>Api.g.ts, BOM 없는 UTF-8 · LF) ──
        if (config.ResolveOutput(modelDirectory, CSharpEmitter.TsClientOutput) is { } tsClientDirectory)
        {
            var emitter = new CSharpEmitter(analysis.Model, config.Namespace, SourceOf, analysis.Signatures, schemaVersions, config.Layout, config.IsEf);
            changes.AddRange(Sync(tsClientDirectory, [.. emitter.EmitTsClient()], "*.g.ts", check, GeneratedText.Utf8));
        }

        // 잠금 파일도 생성 결과의 일부다 (생성한 모델 = 잠긴 모델)
        if (!d.HasErrors)
        {
            var lockText = ModelLock.From(analysis.Model, analysis.Lock).Serialize();
            var current = File.Exists(lockPath) ? File.ReadAllText(lockPath) : null;
            // 줄 끝만 다른 것은 같다고 본다 (Windows 체크아웃 core.autocrlf 가 LF 를 CRLF 로 바꾼다)
            if (current?.Replace("\r\n", "\n", StringComparison.Ordinal) != lockText.Replace("\r\n", "\n", StringComparison.Ordinal))
            {
                changes.Add(new FileChange(current is null ? FileChangeKind.Added : FileChangeKind.Changed, lockPath));
                if (!check) File.WriteAllText(lockPath, lockText);
            }
        }

        return changes;
    }

    /// <summary>
    /// 손으로 쓴 SP 가 이 엔진의 programmable/ 에 없으면 경고 (NEO2019) — SQL Server 에만 있는 SP 목록 (docs/ENTITY_CODEGEN.md §6.3).
    /// 찾는 이름: &lt;Engine name&gt; 또는 ref 의 snake_case (uspConfigGetValue → usp_config_get_value).
    /// </summary>
    private void ReportMissingProcedures(string outputName, string programmable, DiagnosticBag d)
    {
        var engine = outputName switch
        {
            PostgreSqlEmitter.OutputName => Engine.PostgreSql,
            MySqlEmitter.MySqlOutput => Engine.MySql,
            _ => Engine.MariaDb,
        };
        var text = Directory.Exists(programmable)
            ? string.Join("\n", Directory.GetFiles(programmable, "*.sql").Where(f => !f.EndsWith(".g.sql", StringComparison.OrdinalIgnoreCase)).Select(File.ReadAllText))
            : "";
        foreach (var proc in analysis.Model.Domains.SelectMany(x => x.Procs))
        {
            var name = proc.Engines.FirstOrDefault(x => x.Engine == engine)?.Name ?? Naming.ToSnake(proc.Ref);
            if (!Regex.IsMatch(text, $@"\b(FUNCTION|PROCEDURE)\s+(IF\s+NOT\s+EXISTS\s+)?{Regex.Escape(name)}\s*\(", RegexOptions.IgnoreCase))
                d.Warning(Codes.ProcMissingEngine, $"{proc.Ref} 에 해당하는 {name} 이(가) {outputName} 의 programmable/ 에 없습니다 — 그 엔진에서는 부를 수 없습니다.", proc.Location);
        }
    }

    private static bool SameIgnoringLineEndings(byte[] a, byte[] b)
    {
        int i = 0, j = 0;
        while (true)
        {
            if (i < a.Length && a[i] == (byte)'\r' && i + 1 < a.Length && a[i + 1] == (byte)'\n') i++;
            if (j < b.Length && b[j] == (byte)'\r' && j + 1 < b.Length && b[j + 1] == (byte)'\n') j++;
            if (i == a.Length || j == b.Length) return i == a.Length && j == b.Length;
            if (a[i] != b[j]) return false;
            i++;
            j++;
        }
    }

    private static IEnumerable<FileChange> Sync(string directory, IReadOnlyList<GeneratedFile> files, string ownedPattern, bool check, Encoding? encoding = null)
    {
        var changes = new List<FileChange>();
        var wanted = files.ToDictionary(f => Path.GetFullPath(Path.Combine(directory, f.Path)), StringComparer.OrdinalIgnoreCase);

        foreach (var (path, file) in wanted)
        {
            // 바이트로 비교한다 (BOM 유무가 바뀌어도 다시 쓴다). 단 줄 끝(CRLF/LF)은 보지 않는다 — 저장소는 LF 로 체크아웃되고
            // (.gitattributes eol=lf) git 이 커밋할 때 어차피 맞추므로, 줄 끝만 다른 파일을 "다르다"고 하면 --check 가 늘 실패한다.
            var bytes = (encoding ?? GeneratedText.Utf8Bom).GetPreamble().Concat((encoding ?? GeneratedText.Utf8Bom).GetBytes(file.Content)).ToArray();
            var current = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (current is not null && SameIgnoringLineEndings(current, bytes)) continue;

            changes.Add(new FileChange(current is null ? FileChangeKind.Added : FileChangeKind.Changed, path));
            if (!check)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
        }

        if (Directory.Exists(directory))
        {
            foreach (var stale in Directory.GetFiles(directory, ownedPattern).Where(p => !wanted.ContainsKey(Path.GetFullPath(p))))
            {
                changes.Add(new FileChange(FileChangeKind.Removed, stale));
                if (!check) File.Delete(stale);
            }
        }

        return changes;
    }

    /// <summary>생성기가 만드는 refactorlog (프로젝트에 켜진 RefactorLog 가 없을 때).</summary>
    public const string RefactorLogName = "neo-codegen.refactorlog";

    /// <summary>프로젝트에 켜져 있는 (주석이 아닌) &lt;RefactorLog Include&gt; 들.</summary>
    internal static IReadOnlyList<string> ActiveRefactorLogs(string projectText)
        => [.. Regex.Matches(Regex.Replace(projectText, "<!--.*?-->", "", RegexOptions.Singleline), @"<RefactorLog\s+Include=""([^""]+)""")
            .Select(m => m.Groups[1].Value)];

    /// <summary>
    /// SQL Server: 이름 변경을 .refactorlog 에 기록한다. SSDT 는 refactorlog 를 하나만 읽으므로 (둘이면 한쪽 항목이 dacpac 에서 빠진다)
    /// 켜진 것이 하나면 거기에, 없으면 <see cref="RefactorLogName"/> 을 만들고 등록한다 (주석 처리한 손 기록은 건드리지 않는다). 둘 이상이면 오류.
    /// </summary>
    private IEnumerable<FileChange> WriteRefactorLog(string projectPath, IReadOnlyList<RenameOp> renames, string seed, bool check, DiagnosticBag d, out string? newItem)
    {
        newItem = null;
        if (!File.Exists(projectPath)) return [];   // UpdateProject 가 오류를 낸다

        var active = ActiveRefactorLogs(File.ReadAllText(projectPath));
        if (active.Count > 1)
        {
            d.Error(Codes.RefactorLogConflict,
                $"프로젝트에 RefactorLog 가 {active.Count}개 있습니다 ({string.Join(", ", active)}). SSDT 는 하나만 읽어 다른 쪽의 이름 변경이 삭제 + 추가(데이터 손실)가 됩니다 — 하나로 합치세요.",
                new SourceLocation(projectPath, 0));
            return [];
        }
        var relative = active.Count == 1 ? active[0] : RefactorLogName;
        if (active.Count == 0) newItem = relative;
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, relative.Replace('\\', '/')));

        var bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var hasBom = bytes is null || (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        var current = bytes is null ? null : Encoding.UTF8.GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        var updated = RenameEmitter.RefactorLog(current, renames, seed, _now);
        if (updated == current) return [];

        foreach (var op in renames)
        {
            var what = op.IsTable ? $"{op.OldTable} → {op.Entity.TableName}" : $"{op.Entity.TableName}.{op.OldColumn} → {op.Field!.Name}";
            d.Info(op.IsTable ? Codes.EntityRenamed : Codes.FieldRenamed, $"SQL Server: {Path.GetFileName(path)} 에 rename 기록 ({what})", op.Entity.Location);
        }
        if (!check) File.WriteAllBytes(path, [.. hasBom ? GeneratedText.Utf8Bom.GetPreamble() : [], .. Encoding.UTF8.GetBytes(updated)]);
        return [new FileChange(current is null ? FileChangeKind.Added : FileChangeKind.Changed, path)];
    }

    /// <summary>PostgreSQL · MySQL · MariaDB: migrations/&lt;시각&gt;_neo_rename.sql (LF, BOM 없음 — Atlas 파일과 같게) + atlas.sum 갱신.</summary>
    private IEnumerable<FileChange> WriteRenameMigration(string migrations, string sql, bool check)
    {
        var name = RenameEmitter.MigrationName(_now);
        var path = Path.Combine(migrations, name);
        var content = GeneratedText.Utf8.GetBytes(sql);

        var files = Directory.Exists(migrations)
            ? Directory.GetFiles(migrations, "*.sql")
                .Where(f => !string.Equals(Path.GetFileName(f), name, StringComparison.Ordinal))
                .Select(f => (Path.GetFileName(f), File.ReadAllBytes(f)))
                .ToList()
            : [];
        files.Add((name, content));
        var sumPath = Path.Combine(migrations, "atlas.sum");
        var sum = RenameEmitter.AtlasSum(files);

        if (!check)
        {
            Directory.CreateDirectory(migrations);
            File.WriteAllBytes(path, content);
            File.WriteAllBytes(sumPath, GeneratedText.Utf8.GetBytes(sum));
        }
        return
        [
            new FileChange(FileChangeKind.Added, path),
            new FileChange(File.Exists(sumPath) ? FileChangeKind.Changed : FileChangeKind.Added, sumPath),
        ];
    }

    private static IEnumerable<FileChange> UpdateProject(string projectPath, string sqlDirectory, IReadOnlyList<GeneratedFile> files, bool check, DiagnosticBag d, string? refactorLogItem = null)
    {
        var location = new SourceLocation(projectPath, 0);
        if (!File.Exists(projectPath))
        {
            d.Error(Codes.ConfigInvalid, "sqlserverProject 파일이 없습니다.", location);
            return [];
        }

        var bytes = File.ReadAllBytes(projectPath);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = Encoding.UTF8.GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));

        var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        var folder = Path.GetRelativePath(projectDirectory, sqlDirectory);
        if (folder.StartsWith("..", StringComparison.Ordinal))
        {
            d.Error(Codes.ConfigInvalid, $"sqlserver 출력 폴더가 프로젝트 폴더 밖에 있습니다: {sqlDirectory}", location);
            return [];
        }

        // 같은 이름의 손코드 스크립트가 등록되어 있으면 객체가 두 번 정의되어 빌드가 깨진다
        var generatedNames = files.Select(f => Path.GetFileName(f.Path)[..^".g.sql".Length]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prefix = folder.Replace('/', '\\').TrimEnd('\\') + "\\";
        foreach (var item in SqlProjectUpdater.BuildItems(text).Where(i => !i.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            var name = Path.GetFileNameWithoutExtension(item.Replace('\\', '/'));
            if (generatedNames.Contains(name))
                d.Error(Codes.DuplicateDbObject,
                    $"손으로 쓴 '{item}' 이 생성되는 객체 '{name}' 와 같습니다. 생성 결과로 바꾸려면 그 파일을 프로젝트와 디스크에서 지우세요.",
                    location);
        }

        if (refactorLogItem is null && ActiveRefactorLogs(text) is { Count: > 1 } logs)
            d.Warning(Codes.RefactorLogConflict,
                $"프로젝트에 RefactorLog 가 {logs.Count}개 있습니다 ({string.Join(", ", logs)}). SSDT 는 하나만 읽으므로 다른 쪽에 기록된 이름 변경은 배포 때 삭제 + 추가가 됩니다 — 하나로 합치세요.",
                location);

        var updated = SqlProjectUpdater.Update(text, folder, files.Select(f => Path.GetFileName(f.Path)));
        if (refactorLogItem is not null)
        {
            var nl = updated.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var end = updated.LastIndexOf("</Project>", StringComparison.Ordinal);
            updated = updated[..end] + $"  <ItemGroup>{nl}    <RefactorLog Include=\"{refactorLogItem}\" />{nl}  </ItemGroup>{nl}" + updated[end..];
        }
        if (updated == text) return [];

        if (!check)
        {
            var output = Encoding.UTF8.GetBytes(updated);
            File.WriteAllBytes(projectPath, hasBom ? [0xEF, 0xBB, 0xBF, .. output] : output);
        }
        return [new FileChange(FileChangeKind.Changed, projectPath)];
    }
}
