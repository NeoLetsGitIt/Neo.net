using System.Text.Json;
using System.Text.Json.Serialization;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Loading;

/// <summary>
/// 모델 폴더의 neo-codegen.json — 출력 위치 설정 (docs/ENTITY_CODEGEN.md §11.2).
/// outputs 의 경로는 root 기준 상대 경로이고, root 는 이 파일이 있는 폴더 기준 상대 경로다.
/// </summary>
public sealed record CodeGenConfig(string Layout, string Namespace, string Root, IReadOnlyDictionary<string, string> Outputs, string Data = CodeGenConfig.ProceduresData)
{
    public const string FileName = "neo-codegen.json";

    public static readonly IReadOnlySet<string> Layouts = new HashSet<string> { "package", "service" };

    /// <summary>데이터 접근: 생성 저장 프로시저 (기본) 또는 EF Core (§11.5 — 서비스 레이아웃만, 테이블은 EF 마이그레이션).</summary>
    public const string ProceduresData = "procedures";
    public const string EfData = "ef";
    public static readonly IReadOnlySet<string> DataModes = new HashSet<string> { ProceduresData, EfData };

    /// <summary>EF 모드에서 쓸 수 없는 출력 (DB 스크립트 · 손으로 쓴 SP).</summary>
    public static readonly IReadOnlySet<string> SqlOutputNames = new HashSet<string>
    {
        "sqlserver", "sqlserverProject", "sqlserverSource", "postgresql", "mysql", "mariadb",
    };

    public bool IsEf => Data == EfData;

    /// <summary>
    /// 알려진 출력 이름. 패키지형은 contracts / core / web, 서비스형은 contracts / application / infrastructure / web.
    /// client (선택, 두 레이아웃 모두): Neo.Client 기반 C# API 클라이언트 (§11.6) — 없으면 만들지 않는다.
    /// tsClient (선택): @neo/game-client 기반 TS API 클라이언트 (§11.7).
    /// </summary>
    public static readonly IReadOnlySet<string> OutputNames = new HashSet<string>
    {
        "contracts", "core", "application", "infrastructure", "web", "client", "tsClient",
        "sqlserver", "sqlserverProject", "sqlserverSource", "postgresql", "mysql", "mariadb",
    };

    /// <summary>
    /// 손으로 쓴 SP(.sql)를 찾을 폴더: sqlserverSource, 없으면 sqlserverProject 가 있는 폴더. 둘 다 없으면 null.
    /// </summary>
    public string? SqlServerSource(string modelDirectory)
        => ResolveOutput(modelDirectory, "sqlserverSource")
           ?? (ResolveOutput(modelDirectory, "sqlserverProject") is { } project ? Path.GetDirectoryName(project) : null);

    /// <summary>root 를 절대 경로로 (설정 파일 폴더 기준).</summary>
    public string ResolveRoot(string modelDirectory) => Path.GetFullPath(Path.Combine(modelDirectory, Root));

    /// <summary>출력 이름 → 절대 경로. 설정에 없으면 null.</summary>
    public string? ResolveOutput(string modelDirectory, string name)
        => Outputs.TryGetValue(name, out var relative) ? Path.GetFullPath(Path.Combine(ResolveRoot(modelDirectory), relative)) : null;

    public static CodeGenConfig? Load(string modelDirectory, DiagnosticBag diagnostics)
    {
        var path = Path.Combine(modelDirectory, FileName);
        var location = new SourceLocation(path, 0);
        if (!File.Exists(path))
        {
            diagnostics.Error(Codes.ConfigInvalid, $"{FileName} 이 없습니다.", location);
            return null;
        }

        RawConfig? raw;
        try
        {
            raw = JsonSerializer.Deserialize<RawConfig>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException ex)
        {
            diagnostics.Error(Codes.ConfigInvalid, $"JSON 을 읽을 수 없습니다: {ex.Message}", new SourceLocation(path, (int)(ex.LineNumber ?? -1) + 1));
            return null;
        }

        if (raw is null)
        {
            diagnostics.Error(Codes.ConfigInvalid, "내용이 비어 있습니다.", location);
            return null;
        }

        var ok = true;
        if (raw.Layout is null || !Layouts.Contains(raw.Layout))
        {
            diagnostics.Error(Codes.ConfigInvalid, $"layout 은 {string.Join(" / ", Layouts)} 중 하나여야 합니다.", location);
            ok = false;
        }
        if (string.IsNullOrWhiteSpace(raw.Namespace))
        {
            diagnostics.Error(Codes.ConfigInvalid, "namespace 가 필요합니다.", location);
            ok = false;
        }
        var outputs = raw.Outputs ?? [];
        foreach (var name in outputs.Keys.Where(k => !OutputNames.Contains(k)))
        {
            diagnostics.Error(Codes.ConfigInvalid, $"알 수 없는 출력 이름입니다: {name} (가능: {string.Join(", ", OutputNames)})", location);
            ok = false;
        }

        // C# 출력 이름은 레이아웃에 맞아야 한다 (package: core / service: application · infrastructure)
        var misplaced = raw.Layout switch
        {
            "package" => new[] { "application", "infrastructure" },
            "service" => ["core"],
            _ => [],
        };
        foreach (var name in outputs.Keys.Where(misplaced.Contains))
        {
            diagnostics.Error(Codes.ConfigInvalid, $"layout '{raw.Layout}' 에는 출력 '{name}' 을 쓸 수 없습니다 (package: contracts · core · web / service: contracts · application · infrastructure · web).", location);
            ok = false;
        }

        var data = raw.Data ?? ProceduresData;
        if (!DataModes.Contains(data))
        {
            diagnostics.Error(Codes.ConfigInvalid, $"data 는 {string.Join(" / ", DataModes)} 중 하나여야 합니다.", location);
            ok = false;
        }
        else if (data == EfData)
        {
            // EF: 테이블은 EF 마이그레이션이 만든다 — DB 스크립트 출력 · 손으로 쓴 SP 는 쓰지 않는다. DbContext 가 있는 서비스 4계층 전용
            if (raw.Layout is not null && raw.Layout != "service")
            {
                diagnostics.Error(Codes.ConfigInvalid, "data 'ef' 는 layout 'service' 에서만 쓸 수 있습니다 (DbContext 가 있는 Infrastructure 에 생성).", location);
                ok = false;
            }
            foreach (var name in outputs.Keys.Where(SqlOutputNames.Contains))
            {
                diagnostics.Error(Codes.ConfigInvalid, $"data 'ef' 에는 출력 '{name}' 을 쓸 수 없습니다 — 테이블은 EF 마이그레이션이 만든다.", location);
                ok = false;
            }
        }

        return ok ? new CodeGenConfig(raw.Layout!, raw.Namespace!, raw.Root ?? ".", outputs, data) : null;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private sealed record RawConfig(
        [property: JsonPropertyName("$schema")] string? Schema,
        [property: JsonPropertyName("layout")] string? Layout,
        [property: JsonPropertyName("namespace")] string? Namespace,
        [property: JsonPropertyName("root")] string? Root,
        [property: JsonPropertyName("data")] string? Data,
        [property: JsonPropertyName("outputs")] Dictionary<string, string>? Outputs);
}
