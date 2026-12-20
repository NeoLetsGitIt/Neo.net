using System.Text;
using Neo.CodeGen.Loading;
using Neo.CodeGen.Model;
using static Neo.CodeGen.Emit.CSharp.CSharpSyntax;

namespace Neo.CodeGen.Emit.CSharp;

/// <summary>
/// C# 출력 (docs/ENTITY_CODEGEN.md §6.2 · §7 · §11.4):
/// <list type="bullet">
/// <item>contracts — Dto · Save…Request · &lt;도메인&gt;Routes · enum (의존성 없음)</item>
/// <item>core — ProcedureCall 기술자 · Repository · Service(partial, 훅) · DI 등록 (Neo.Data) — 패키지 레이아웃</item>
/// <item>application / infrastructure — core 를 나눈 것 (서비스 · 인터페이스 / 구현 · 기술자) — 서비스 레이아웃</item>
/// <item>web — Map&lt;엔티티&gt;Api · Map&lt;도메인&gt;ProcedureApi (Minimal API, Neo.Web)</item>
/// </list>
/// 복합 PK 엔티티는 키를 순서대로 받는다 (경로 /{a}/{b}, 저장소 · 서비스 · 훅 인자).
/// </summary>
public sealed partial class CSharpEmitter(
    EntityModel model,
    string rootNamespace,
    Func<SourceLocation, string> sourceOf,
    IReadOnlyDictionary<string, ProcSignature>? signatures = null,
    IReadOnlyDictionary<Engine, string>? schemaVersions = null,
    string layout = CSharpEmitter.PackageLayout,
    bool entityFramework = false)
{
    /// <summary>
    /// EF 모드 (<c>"data": "ef"</c>, §11.5): 저장소를 EF Core 로 구현하고 엔티티 · 구성 클래스를 Infrastructure 에 만든다.
    /// 프로시저 기술자 · 연결 이름 · 스키마 버전은 만들지 않는다. 인터페이스 · 서비스 · API 는 프로시저 모드와 같다.
    /// </summary>
    private bool IsEf => entityFramework;

    /// <summary>엔진 → 스키마 버전 (생성한 DB 스크립트의 해시). 있으면 &lt;도메인&gt;Schema 와 시작 검사 등록을 만든다 (§10.2).</summary>
    private bool HasSchemaVersion => schemaVersions is { Count: > 0 };

    public const string PackageLayout = "package";
    public const string ServiceLayout = "service";

    public const string ContractsOutput = "contracts";
    public const string CoreOutput = "core";
    public const string ApplicationOutput = "application";
    public const string InfrastructureOutput = "infrastructure";
    public const string WebOutput = "web";

    /// <summary>레이아웃이 쓰는 C# 출력 이름.</summary>
    public static IReadOnlyList<string> Outputs(string layout) => layout == ServiceLayout
        ? [ContractsOutput, ApplicationOutput, InfrastructureOutput, WebOutput]
        : [ContractsOutput, CoreOutput, WebOutput];

    private const string Nl = "\n";

    /// <summary>
    /// 서비스 레이아웃 (4계층): 서비스 · 저장소 인터페이스는 Application, 저장소 구현 · 프로시저 기술자 · 연결 이름은 Infrastructure.
    /// 패키지 레이아웃은 둘 다 core (루트 네임스페이스) 에 한 파일씩 둔다.
    /// </summary>
    private bool IsService => layout == ServiceLayout;

    private string ContractsNs => $"{rootNamespace}.Contracts";
    private string CoreNs => rootNamespace;
    private string AppNs => IsService ? $"{rootNamespace}.Application" : rootNamespace;
    private string InfraNs => IsService ? $"{rootNamespace}.Infrastructure" : rootNamespace;
    private string AppOutput => IsService ? ApplicationOutput : CoreOutput;
    private string InfraOutput => IsService ? InfrastructureOutput : CoreOutput;
    private string WebNs => $"{rootNamespace}.Web";

    /// <summary>서비스 레이아웃의 web 은 Application 네임스페이스가 바깥 네임스페이스가 아니라서 using 이 필요하다.</summary>
    private string AppUsing => IsService ? $"using {AppNs};{Nl}" : "";

    /// <summary>서비스 레이아웃 파일의 using (System 먼저, 그다음 이름순).</summary>
    private static string Usings(params string[] namespaces)
        => string.Concat(namespaces.Distinct()
            .OrderBy(n => n == "System" || n.StartsWith("System.", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(n => n, StringComparer.Ordinal)
            .Select(n => $"using {n};{Nl}"));

    public IEnumerable<GeneratedFile> Emit()
    {
        foreach (var domain in model.Domains)
        {
            var entities = domain.Entities.Where(HasCrud).ToList();

            foreach (var e in domain.Enums)
                yield return File(ContractsOutput, e.Name, EnumFile(e));

            foreach (var entity in entities)
            {
                yield return File(ContractsOutput, Dto(entity), DtoFile(entity));
                if (CrudShape.WriteFields(entity).Any() && HasWrite(entity))
                    yield return File(ContractsOutput, Request(entity), RequestFile(entity));
                if (HasOptions(entity))
                    yield return File(ContractsOutput, Option(entity), OptionFile(entity));
            }

            // 손으로 쓴 SP 연결 — 시그니처 대조에 성공한 것만 (실패는 이미 오류로 보고했다)
            var procs = BoundProcs(domain);
            foreach (var file in ProcContractFiles(procs))
                yield return file;

            // 액션 (§3.6): 입력 · 출력 · 경로 (contracts), 인터페이스 (core / application), 엔드포인트 (web)
            foreach (var file in ActionContractFiles(domain))
                yield return file;
            if (domain.Actions.Count > 0)
            {
                yield return File(AppOutput, ActionsInterface(domain), ActionInterfaceFile(domain));
                yield return File(WebOutput, $"{domain.Name}ActionApi", ActionApiFile(domain));
            }
            if (ActionsOnly(domain)) continue;   // 저장소 · 연결 · 등록 파일 없음

            // EF: 모든 엔티티의 테이블 매핑 (CRUD 가 없는 엔티티 · 복합 키도 테이블은 필요하다)
            if (IsEf)
            {
                foreach (var entity in domain.Entities)
                    yield return File(InfrastructureOutput, EfEntity(entity), EfEntityFile(entity));
            }

            // CRUD 엔티티 · SP 가 없는 도메인(빈 모델로 시작한 서비스 등)도 도메인 단위 파일(등록 메서드 · DataSource …)은 만든다 —
            // 손코드(Add<이름>Application / Add<이름>Infrastructure)가 처음부터 부르기 때문이다.
            var apiProcs = procs.Where(p => p.HasApi).ToList();
            if (entities.Any(HasApi) || apiProcs.Count > 0)
                yield return File(ContractsOutput, $"{domain.Name}Routes", RoutesFile(domain, entities.Where(HasApi).ToList(), apiProcs));

            if (!IsEf)
            {
                yield return File(InfraOutput, $"{domain.Name}Procedures", ProceduresFile(domain, entities, procs));
                yield return File(InfraOutput, $"{domain.Name}DataSource", DataSourceFile(domain));
                if (HasSchemaVersion)
                    yield return File(InfraOutput, $"{domain.Name}Schema", SchemaFile(domain));
            }
            foreach (var entity in entities)
            {
                foreach (var file in RepositoryFiles(domain, entity))
                    yield return file;
                yield return File(AppOutput, $"{entity.Name}Service", ServiceFile(domain, entity));
            }
            if (procs.Count > 0)
            {
                foreach (var file in StoredProceduresFiles(domain, procs))
                    yield return file;
            }
            if (IsService)
            {
                yield return File(ApplicationOutput, $"{domain.Name}GeneratedServices", ApplicationServicesFile(domain, entities));
                yield return File(InfrastructureOutput, $"{domain.Name}GeneratedServices", InfrastructureServicesFile(domain, entities, procs.Count > 0));
            }
            else
            {
                yield return File(CoreOutput, $"{domain.Name}GeneratedServices", ServicesFile(domain, entities, procs.Count > 0));
            }

            foreach (var entity in entities.Where(HasApi))
                yield return File(WebOutput, $"{entity.Name}Api", ApiFile(domain, entity));
            if (apiProcs.Count > 0)
                yield return File(WebOutput, $"{domain.Name}ProcedureApi", ProcedureApiFile(domain, apiProcs));
        }
    }

    private static GeneratedFile File(string output, string name, string content)
        => new(output, $"{name}.g.cs", GeneratedText.Normalize(content));

    // ───────────────────────── 이름 ─────────────────────────

    private static bool HasCrud(EntityDef e) => e.KeyFields.Any() && CrudShape.Ops(e).Any();
    private static bool HasOptions(EntityDef e) => CrudShape.OptionsField(e) is not null && CrudShape.Ops(e).Contains(CrudOp.List);
    private static bool HasApi(EntityDef e) => e.Api is { Mode: not ApiMode.None };
    private static bool HasWrite(EntityDef e) => CrudShape.Ops(e).Any(op => op is CrudOp.Insert or CrudOp.Update);
    private static bool ApiWrites(EntityDef e) => e.Api is { Mode: ApiMode.Crud };

    private static string Dto(EntityDef e) => $"{e.Name}Dto";
    private static string Request(EntityDef e) => $"Save{e.Name}Request";
    private static string Option(EntityDef e) => $"{e.Name}Option";
    private static string Plural(EntityDef e) => e.Plural ?? e.Name + "s";
    private static string ProcMember(DomainDef d, string procedureName) => procedureName[("usp" + d.Name).Length..];
    private static string Prop(FieldDef f) => Naming.CsName(f);
    private static string Arg(FieldDef f) => Identifier(char.ToLowerInvariant(Prop(f)[0]) + Prop(f)[1..]);
    private static string LookupSuffix(UniqueDef u) => "By" + string.Concat(u.Fields.Select(Naming.ToPascal));

    private static readonly HashSet<string> Keywords =
    [
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while",
    ];

    /// <summary>목록 거르기 매개변수 (<c>int? listId, bool? isDone, TodoPriority[]? priority, DateOnly? dueDateFrom, </c>) — null (배열은 비어도) 이면 거르지 않는다.</summary>
    private string FilterParams(EntityDef e) => string.Concat(CrudShape.FilterParams(e).Select(p => $"{FilterType(p)} {FilterArg(p)}, "));

    private static string FilterArgs(EntityDef e) => string.Concat(CrudShape.FilterParams(e).Select(p => $"{FilterArg(p)}, "));

    /// <summary>거르기 매개변수의 C# 이름 = 쿼리 매개변수 이름: 같은 값 · 여러 값은 필드 이름, 범위는 …From · …To, null 여부는 …IsNull.</summary>
    internal static string FilterArg(FilterParam p)
    {
        var camel = char.ToLowerInvariant(Prop(p.Field)[0]) + Prop(p.Field)[1..];
        return p.Kind switch
        {
            FilterParamKind.From => camel + "From",
            FilterParamKind.To => camel + "To",
            FilterParamKind.IsNull => camel + "IsNull",
            _ => Identifier(camel),
        };
    }

    private string FilterType(FilterParam p) => p.Kind switch
    {
        FilterParamKind.In => $"{Type(p.Field.Type, model)}[]?",
        FilterParamKind.IsNull => "bool?",
        _ => $"{Type(p.Field.Type, model)}?",
    };

    // ───────────────────────── 키 (복합 키는 순서대로) ─────────────────────────

    /// <summary>키 매개변수 (<c>int listId, int tagId</c>).</summary>
    private string KeyParams(EntityDef e) => string.Join(", ", e.KeyFields.Select(k => $"{Type(k.Type, model)} {Arg(k)}"));

    private static string KeyArgs(EntityDef e) => string.Join(", ", e.KeyFields.Select(Arg));

    /// <summary>ProcArgs 의 키 항목 (<c>["list_id"] = listId, ["tag_id"] = tagId</c>).</summary>
    private static string KeyProcArgs(EntityDef e) => string.Join(", ", e.KeyFields.Select(k => $"[\"{k.Name}\"] = {Arg(k)}"));

    /// <summary>경로의 키 자리 (<c>{listId:int}/{tagId:int}</c>).</summary>
    private string KeyRoute(EntityDef e) => string.Join("/", e.KeyFields.Select(k => $"{{{Arg(k).TrimStart('@')}{Constraint(k)}}}"));

    private static string Identifier(string name) => Keywords.Contains(name) ? "@" + name : name;

    private static string RoutePrefix(DomainDef d) => "api/" + KebabFromPascal(d.Name);
    private static string Route(DomainDef d, EntityDef e) => $"{RoutePrefix(d)}/{e.Api?.Route ?? KebabFromPascal(Naming.Noun(d.Name, Plural(e)))}";
    private static string LookupRoute(UniqueDef u) => "by-" + string.Join('-', u.Fields.Select(Kebab));

    private string Header(SourceLocation location) => GeneratedText.CSharpHeader(sourceOf(location)) + Nl + Nl;

    private static string Summary(string? text, string indent = "")
        => text is null ? "" : $"{indent}/// <summary>{Doc(text)}</summary>{Nl}";

    // ───────────────────────── contracts ─────────────────────────

    private string EnumFile(EnumDef e)
    {
        var sb = new StringBuilder(Header(e.Location));
        sb.Append($"namespace {ContractsNs};{Nl}{Nl}");
        sb.Append(Summary(e.Description));
        if (e.Flags) sb.Append($"[Flags]{Nl}");
        sb.Append($"public enum {e.Name} : {Type(e.BaseType, model)}{Nl}{{{Nl}");
        foreach (var v in e.Values)
        {
            sb.Append(Summary(v.Description, "    "));
            sb.Append($"    {v.Name} = {v.Value},{Nl}");
        }
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private string DtoFile(EntityDef e)
    {
        var fields = CrudShape.ReadFields(e).ToList();
        var sb = new StringBuilder(Header(e.Location));
        sb.Append($"using System.Text.Json.Serialization;{Nl}{Nl}namespace {ContractsNs};{Nl}{Nl}");
        sb.Append(Summary(e.Description ?? $"{e.Name} 응답"));
        sb.Append($"public sealed record {Dto(e)}({Nl}");
        sb.Append(string.Join($",{Nl}", fields.Select(f => $"    {JsonName(f)}{Type(f, model)} {Prop(f)}")));
        sb.Append($");{Nl}");
        return sb.ToString();
    }

    private string RequestFile(EntityDef e)
    {
        var fields = CrudShape.WriteFields(e).ToList();
        var sb = new StringBuilder(Header(e.Location));
        sb.Append($"using System.ComponentModel.DataAnnotations;{Nl}using System.Text.Json.Serialization;{Nl}{Nl}namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(e.Name)} 추가 · 수정 공용 요청 (폼 바인딩을 위해 클래스 + set).</summary>{Nl}");
        sb.Append($"public sealed class {Request(e)}{Nl}{{{Nl}");
        foreach (var f in fields)
        {
            sb.Append(Summary(f.Description, "    "));
            var resolved = CrudShape.Resolve(f.Type, model);
            if (!f.Nullable && IsReference(resolved)) sb.Append(f.NotBlank ? $"    [Required]{Nl}" : $"    [Required(AllowEmptyStrings = true)]{Nl}");   // notBlank: 빈 문자열 · 공백만 → 400
            if (f.MinLength is { } minLength) sb.Append($"    [MinLength({minLength})]{Nl}");
            if (resolved.Kind is TypeKind.String && resolved.Length is > 0 and var length) sb.Append($"    [StringLength({length})]{Nl}");
            if (resolved.Kind is TypeKind.SysName) sb.Append($"    [StringLength({LogicalType.SysNameLength})]{Nl}");
            if (f.Type.Kind == TypeKind.Enum) sb.Append($"    [EnumDataType(typeof({CrudShape.FindEnum(f.Type, model).Name}))]{Nl}");
            if (f.ApiName is not null) sb.Append($"    [JsonPropertyName(\"{Camel(Naming.ApiName(f))}\")]{Nl}");
            sb.Append($"    public {Type(f, model)} {Prop(f)} {{ get; set; }}{Initializer(f)}{Nl}{Nl}");
        }

        var read = CrudShape.ReadFields(e).Select(f => f.Name).ToHashSet();
        if (fields.All(f => read.Contains(f.Name)))
        {
            sb.Append($"    /// <summary>조회한 값으로 수정 요청을 채운다.</summary>{Nl}");
            sb.Append($"    public static {Request(e)} From({Dto(e)} dto) => new(){Nl}    {{{Nl}");
            foreach (var f in fields) sb.Append($"        {Prop(f)} = dto.{Prop(f)},{Nl}");
            sb.Append($"    }};{Nl}");
        }
        else
        {
            sb.Length -= Nl.Length;   // 마지막 빈 줄
        }
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    /// <summary>드롭다운 항목: 키와 표시 필드만 (Dto 와 같은 이름 · 타입).</summary>
    private string OptionFile(EntityDef e)
    {
        var label = CrudShape.OptionsField(e)!;
        var fields = e.KeyFields.Append(label).Distinct().ToList();
        var sb = new StringBuilder(Header(e.Location));
        sb.Append($"using System.Text.Json.Serialization;{Nl}{Nl}namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(e.Name)} 드롭다운 항목 — GET …/options (페이지 없이 목록 정렬 순서, 최대 {CrudShape.MaxOptions}건).</summary>{Nl}");
        sb.Append($"public sealed record {Option(e)}({Nl}");
        sb.Append(string.Join($",{Nl}", fields.Select(f => $"    {JsonName(f)}{Type(f, model)} {Prop(f)}")));
        sb.Append($");{Nl}");
        return sb.ToString();
    }

    private string Initializer(FieldDef f)
    {
        if (f.DefaultValue is { } literal) return $" = {Literal(literal, f.Type, model)};";
        if (f.Nullable) return "";
        var resolved = CrudShape.Resolve(f.Type, model);
        return resolved.Kind switch
        {
            TypeKind.String or TypeKind.SysName or TypeKind.Json => " = string.Empty;",
            TypeKind.Binary => " = [];",
            _ => "",
        };
    }

    private static string JsonName(FieldDef f) => f.ApiName is null ? "" : $"[property: JsonPropertyName(\"{Camel(Naming.ApiName(f))}\")] ";

    private static string Camel(string pascal) => char.ToLowerInvariant(pascal[0]) + pascal[1..];

    private string RoutesFile(DomainDef d, IReadOnlyList<EntityDef> entities, IReadOnlyList<BoundProc> procs)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} API 경로 (서버 엔드포인트 · 클라이언트 호출 공용).</summary>{Nl}");
        sb.Append($"public static class {d.Name}Routes{Nl}{{{Nl}");
        sb.Append($"    public const string Prefix = \"{RoutePrefix(d)}\";{Nl}");
        foreach (var e in entities)
        {
            var route = Route(d, e);
            sb.Append($"{Nl}    public const string {Plural(e)} = \"{route}\";{Nl}{Nl}");
            sb.Append($"    public static string {e.Name}({KeyParams(e)}){Nl}");
            sb.Append($"        => FormattableString.Invariant($\"{route}/{string.Join("/", e.KeyFields.Select(k => "{" + Segment(k, Arg(k)) + "}"))}\");{Nl}");
            foreach (var u in CrudShape.Lookups(e))
            {
                var fields = u.Fields.Select(n => e.FindField(n)!).ToList();
                sb.Append($"{Nl}    public static string {e.Name}{LookupSuffix(u)}({string.Join(", ", fields.Select(f => $"{Type(f.Type, model)} {Arg(f)}"))}){Nl}");
                sb.Append($"        => FormattableString.Invariant($\"{route}/{LookupRoute(u)}/{string.Join("/", fields.Select(f => "{" + Segment(f, Arg(f)) + "}"))}\");{Nl}");
            }
        }
        sb.Append(ProcRoutes(procs));
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private string Segment(FieldDef f, string arg)
    {
        var resolved = CrudShape.Resolve(f.Type, model);
        if (IsReference(resolved)) return $"Uri.EscapeDataString({arg})";
        return f.Type.Kind == TypeKind.Enum ? $"({Type(resolved, model)}){arg}" : arg;
    }

    // ───────────────────────── core ─────────────────────────

    private string ProceduresFile(DomainDef d, IReadOnlyList<EntityDef> entities, IReadOnlyList<BoundProc> procs)
    {
        var sb = new StringBuilder(Header(d.Location));
        var usesNeoData = procs.Count > 0;   // NameOverrides · RowOutputs 의 DbProvider
        sb.Append($"using System.Data;{Nl}using Neo.Core.Results;{Nl}{(usesNeoData ? $"using Neo.Data;{Nl}" : "")}using Neo.Data.Procedures;{Nl}{Nl}namespace {InfraNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} 도메인 저장 프로시저 기술자 (엔진별 이름 · 호출은 dialect 가 정한다).</summary>{Nl}");
        sb.Append($"internal static class {d.Name}Procedures{Nl}{{{Nl}");
        sb.Append($"    public static readonly ErrorDomain Errors = new(\"{d.ErrorPrefix}\", new Dictionary<int, DomainError>{Nl}    {{{Nl}");
        foreach (var error in d.Errors)
            sb.Append($"        [{error.Code}] = new(ErrorType.{ErrorTypeName(error.Kind)}, \"{error.Key}\"),{Nl}");
        sb.Append($"    }});{Nl}");

        foreach (var e in entities)
        {
            var keys = e.KeyFields.Select(k => Param(k)).ToList();
            // SP 파라미터 순서와 같게 (MySQL 은 위치로 부른다): 동시성 토큰 다음 맨 뒤에 소유자 (NULL = 모든 사용자)
            var version = e.RowVersion is { } v ? new[] { Param(v) } : [];
            var owner = e.Owner is { } o ? new[] { Param(o) } : [];
            foreach (var op in CrudShape.Ops(e))
            {
                var name = Naming.CrudProcedure(d, e, op);
                var parameters = op switch
                {
                    CrudOp.Get => [.. keys, .. owner],
                    CrudOp.Delete => [.. keys, .. version, .. owner],
                    CrudOp.List => ListParams(e),
                    CrudOp.Insert => [.. CrudShape.InsertFields(e).Select(f => Param(f)), .. e.Fields.Where(f => f.Identity).Select(f => Param(f, "Output"))],
                    CrudOp.Update => [.. keys, .. CrudShape.UpdateFields(e).Select(f => Param(f)), .. version, .. owner],
                    _ => new List<string>(),
                };
                sb.Append(Descriptor(d, e, name, parameters));
            }
            foreach (var u in CrudShape.Lookups(e))
                sb.Append(Descriptor(d, e, Naming.LookupProcedure(d, e, u), [.. u.Fields.Select(n => Param(e.FindField(n)!)), .. owner]));
        }
        foreach (var p in procs)
            sb.Append(ProcDescriptor(d, p));
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private static string ErrorTypeName(ErrorKind kind) => kind switch
    {
        ErrorKind.Validation => "Validation",
        ErrorKind.NotFound => "NotFound",
        ErrorKind.Conflict => "Conflict",
        ErrorKind.Unauthorized => "Unauthorized",
        ErrorKind.Forbidden => "Forbidden",
        ErrorKind.PreconditionFailed => "PreconditionFailed",
        _ => "Failure",
    };

    private string Descriptor(DomainDef d, EntityDef e, string procedureName, IReadOnlyList<string> parameters)
    {
        var member = ProcMember(d, procedureName);
        var list = parameters.Count == 0 ? "[]" : $"[{Nl}{string.Join($",{Nl}", parameters.Select(p => "            " + p))},{Nl}        ]";
        return $"{Nl}    /// <summary>{procedureName}</summary>{Nl}" +
               $"    public static readonly ProcedureCall {member} = new({Nl}" +
               $"        \"{d.Name}\", \"{member}\", \"{d.Schema}\",{Nl}" +
               $"        {list},{Nl}" +
               $"        Errors, \"{e.Name}\");{Nl}";
    }

    private string Param(FieldDef f, string? direction = null)
        => $"new(\"{f.Name}\", {ProcParamType(f.Type, model)}{(direction is null ? "" : $", Direction: ProcParamDirection.{direction}")})";

    private List<string> ListParams(EntityDef e)
    {
        var list = new List<string>();
        if (CrudShape.SearchFields(e).Count > 0)
            list.Add($"new(\"search\", DbType.String, Size: {CrudShape.SearchLength(e, model)})");
        list.AddRange(CrudShape.FilterParams(e).Select(FilterProcParam));   // SP 파라미터 순서와 같게 (MySQL 은 위치로 부른다)
        if (e.Owner is { } owner) list.Add(Param(owner));
        list.Add("new(\"offset\", DbType.Int32)");
        list.Add("new(\"fetch\", DbType.Int32)");
        list.Add("new(\"total_count\", DbType.Int32, Direction: ProcParamDirection.Output)");
        return list;
    }

    private string FilterProcParam(FilterParam p) => p.Kind switch
    {
        FilterParamKind.In => $"new(\"{p.Name}\", DbType.String, Size: {FilterParam.InLength})",
        FilterParamKind.IsNull => $"new(\"{p.Name}\", DbType.Boolean)",
        _ => $"new(\"{p.Name}\", {ProcParamType(p.Field.Type, model)})",
    };

    private string DataSourceFile(DomainDef d)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using System.Data.Common;{Nl}using Neo.Data.Procedures;{Nl}{Nl}namespace {InfraNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} 도메인이 쓰는 DB 연결 이름. 등록 메서드(손코드)가 싱글턴으로 넣는다.</summary>{Nl}");
        sb.Append($"public sealed record {d.Name}DataSource(string ConnectionName){Nl}{{{Nl}");
        sb.Append($"    internal ProcOptions Options(DbTransaction? transaction) => new(ConnectionName, transaction);{Nl}");
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private IReadOnlyList<GeneratedFile> RepositoryFiles(DomainDef d, EntityDef e)
    {
        var ops = CrudShape.Ops(e).ToHashSet();
        var keyParam = KeyParams(e);
        const string tail = "DbTransaction? transaction = null, CancellationToken cancellationToken = default";
        var hasSearch = CrudShape.SearchFields(e).Count > 0;
        var procs = $"{d.Name}Procedures";
        var dto = Dto(e);
        var owner = e.Owner;
        // 소유자 필드 (SP): 지금 범위의 소유자를 마지막 인자로 넘긴다 — null 이면 (모든 사용자 범위) SP 가 거르지 않는다
        var ownerArg = owner is null ? "" : $", [\"{owner.Name}\"] = {DataOwnerVar}.UserId";

        // Op · Lookup 은 EF 구현이 같은 시그니처의 본문을 만들 때 쓴다
        var members = new List<RepoMember>();
        if (ops.Contains(CrudOp.Get))
        {
            members.Add(new(CrudOp.Get, null, $"Task<Result<{dto}>> GetAsync({keyParam}, {tail})",
                ProcBody(e, dto, $"executor.QuerySingleAsync({procs}.{ProcMember(d, Naming.CrudProcedure(d, e, CrudOp.Get))}, new ProcArgs {{ {KeyProcArgs(e)}{ownerArg} }}, Map, source.Options(transaction), cancellationToken)")));
        }
        foreach (var u in CrudShape.Lookups(e))
        {
            var fields = u.Fields.Select(n => e.FindField(n)!).ToList();
            members.Add(new(null, u, $"Task<Result<{dto}>> Get{LookupSuffix(u)}Async({string.Join(", ", fields.Select(f => $"{Type(f.Type, model)} {Arg(f)}"))}, {tail})",
                ProcBody(e, dto, $"executor.QuerySingleAsync({procs}.{ProcMember(d, Naming.LookupProcedure(d, e, u))}, new ProcArgs {{ {string.Join(", ", fields.Select(f => $"[\"{f.Name}\"] = {Arg(f)}"))}{ownerArg} }}, Map, source.Options(transaction), cancellationToken)")));
        }
        if (ops.Contains(CrudOp.List))
        {
            var body = new StringBuilder($"    {{{Nl}");
            body.Append(OwnerPrelude(e, $"PagedResult<{dto}>"));
            var filterArgs = string.Concat(CrudShape.FilterParams(e).Select(p => $"[\"{p.Name}\"] = {FilterProcValue(p)}, "));
            var listOwner = owner is null ? "" : $"[\"{owner.Name}\"] = {DataOwnerVar}.UserId, ";
            body.Append($"        var args = new ProcArgs {{ {(hasSearch ? "[\"search\"] = string.IsNullOrWhiteSpace(search) ? null : search.Trim(), " : "")}{filterArgs}{listOwner}[\"offset\"] = page.Skip, [\"fetch\"] = page.Size }};{Nl}");
            body.Append($"        var rows = await executor.QueryAsync({procs}.{ProcMember(d, Naming.CrudProcedure(d, e, CrudOp.List))}, args, Map, source.Options(transaction), cancellationToken).ConfigureAwait(false);{Nl}");
            body.Append($"        return rows.Map(items => new PagedResult<{dto}>(items, page.Page, page.Size, args.Get<int>(\"total_count\")));{Nl}");
            body.Append($"    }}{Nl}");
            members.Add(new(CrudOp.List, null, $"Task<Result<PagedResult<{dto}>>> ListAsync({(hasSearch ? "string? search, " : "")}{FilterParams(e)}PageRequest page, {tail})", body.ToString()));
        }
        if (ops.Contains(CrudOp.Insert))
        {
            var write = CrudShape.WriteFields(e).Select(f => f.Name).ToHashSet();
            var args = CrudShape.InsertFields(e).Where(f => write.Contains(f.Name)).Select(f => $"[\"{f.Name}\"] = request.{Prop(f)}")
                .Concat(owner is null ? [] : [$"[\"{owner.Name}\"] = {CurrentUserId}"]);
            members.Add(new(CrudOp.Insert, null, $"Task<Result<{dto}>> InsertAsync({Request(e)} request, {tail})",
                ProcBody(e, dto, $"executor.QuerySingleAsync({procs}.{ProcMember(d, Naming.CrudProcedure(d, e, CrudOp.Insert))}, new ProcArgs {{ {string.Join(", ", args)} }}, Map, source.Options(transaction), cancellationToken)", insert: true)));
        }
        // 동시성 토큰: null 이면 검사하지 않는다. 다르면 PreconditionFailed (412)
        var version = e.RowVersion;
        var versionParam = version is null ? "" : $"long? {Arg(version)} = null, ";
        var versionArg = version is null ? "" : $", [\"{version.Name}\"] = {Arg(version)}";
        if (ops.Contains(CrudOp.Update))
        {
            var args = new[] { KeyProcArgs(e) }.Concat(CrudShape.UpdateFields(e).Select(f => $"[\"{f.Name}\"] = request.{Prop(f)}"));
            members.Add(new(CrudOp.Update, null, $"Task<Result<{dto}>> UpdateAsync({keyParam}, {Request(e)} request, {versionParam}{tail})",
                ProcBody(e, dto, $"executor.QuerySingleAsync({procs}.{ProcMember(d, Naming.CrudProcedure(d, e, CrudOp.Update))}, new ProcArgs {{ {string.Join(", ", args)}{versionArg}{ownerArg} }}, Map, source.Options(transaction), cancellationToken)")));
        }
        if (ops.Contains(CrudOp.Delete))
        {
            members.Add(new(CrudOp.Delete, null, $"Task<Result> DeleteAsync({keyParam}, {versionParam}{tail})",
                ProcBody(e, null, $"executor.ExecuteAsync({procs}.{ProcMember(d, Naming.CrudProcedure(d, e, CrudOp.Delete))}, new ProcArgs {{ {KeyProcArgs(e)}{versionArg}{ownerArg} }}, source.Options(transaction), cancellationToken)")));
        }

        var contract = new StringBuilder();
        contract.Append(IsEf
            ? $"/// <summary>{Doc(e.Name)} 저장소 — EF Core. transaction 을 넘기면 그 트랜잭션에 참여한다 (DbContext 와 같은 연결).</summary>{Nl}"
            : $"/// <summary>{Doc(e.Name)} 저장소 — 저장 프로시저 호출. transaction 을 넘기면 그 트랜잭션 안에서 실행한다.</summary>{Nl}");
        contract.Append($"public interface I{e.Name}Repository{Nl}{{{Nl}");
        contract.Append(string.Join(Nl, members.Select(m => $"    {m.Signature};{Nl}")));
        contract.Append($"}}{Nl}");

        if (IsEf)
        {
            return
            [
                File(ApplicationOutput, $"I{e.Name}Repository",
                    Header(e.Location) + Usings("System.Data.Common", ContractsNs, "Neo.Core.Paging", "Neo.Core.Results") + $"{Nl}namespace {AppNs};{Nl}{Nl}" + contract),
                File(InfrastructureOutput, $"{e.Name}Repository",
                    Header(e.Location) + Usings([
                        "System.Data.Common", "Microsoft.EntityFrameworkCore", ContractsNs, AppNs, "Neo.Core.Paging", "Neo.Core.Results", "Neo.Data.EntityFramework",
                        .. e.Owner is null ? [] : new[] { "Neo.Core.Abstractions" }])
                    + $"{Nl}namespace {InfraNs};{Nl}{Nl}" + EfRepositoryClass(e, members)),
            ];
        }

        var sb = new StringBuilder();
        if (owner is not null)
            sb.Append($"/// <summary>소유자 필드 {Doc(owner.Name)}: 지금 범위(IOwnerScope — 기본은 로그인 사용자)의 행만 다룬다. 남의 행은 없는 행과 같게 404.</summary>{Nl}");
        sb.Append(owner is null
            ? $"internal sealed partial class {e.Name}Repository(IProcedureExecutor executor, {d.Name}DataSource source) : I{e.Name}Repository{Nl}{{{Nl}"
            : $"internal sealed partial class {e.Name}Repository(IProcedureExecutor executor, {d.Name}DataSource source, IOwnerScope owners) : I{e.Name}Repository{Nl}{{{Nl}");
        foreach (var (_, _, signature, body) in members)
        {
            var isAsync = body.TrimStart().StartsWith('{');
            sb.Append($"    public {(isAsync ? "async " : "")}{signature}{Nl}{body}{Nl}");
        }

        var read = CrudShape.ReadFields(e).ToList();
        sb.Append($"    internal static {dto} Map(DbDataReader r){Nl}    {{{Nl}");
        for (var i = 0; i < read.Count; i++)
            sb.Append($"        var o{i} = r.GetOrdinal(\"{read[i].Name}\");{Nl}");
        sb.Append($"        return new({Nl}");
        sb.Append(string.Join($",{Nl}", read.Select((f, i) => $"            {Read(f, model, $"o{i}")}")));
        sb.Append($");{Nl}    }}{Nl}}}{Nl}");

        string[] implUsings = ["System.Data.Common", ContractsNs, "Neo.Core.Paging", "Neo.Core.Results", "Neo.Data.Procedures", .. owner is null ? [] : new[] { "Neo.Core.Abstractions" }];
        if (!IsService)
        {
            // 패키지: 인터페이스와 구현을 한 파일에
            var file = Header(e.Location) + Usings(implUsings) + $"{Nl}namespace {CoreNs};{Nl}{Nl}" + contract + Nl + sb;
            return [File(CoreOutput, $"{e.Name}Repository", file)];
        }

        // 서비스: 인터페이스는 Application (서비스가 쓴다), 구현은 Infrastructure
        return
        [
            File(ApplicationOutput, $"I{e.Name}Repository",
                Header(e.Location) + Usings("System.Data.Common", ContractsNs, "Neo.Core.Paging", "Neo.Core.Results") + $"{Nl}namespace {AppNs};{Nl}{Nl}" + contract),
            File(InfrastructureOutput, $"{e.Name}Repository",
                Header(e.Location) + Usings([.. implUsings, AppNs]) + $"{Nl}namespace {InfraNs};{Nl}{Nl}" + sb),
        ];
    }

    /// <summary>소유자 필드가 있는 저장소에서 지금 범위의 소유자를 담는 지역 변수.</summary>
    private const string DataOwnerVar = "dataOwner";

    /// <summary>
    /// 소유자 필드가 있으면 지금 범위의 소유자를 읽고, 로그인하지 않았고 범위도 없으면 Unauthorized (API 는 로그인을 요구하므로 HTTP 로는 오지 않는다).
    /// 추가는 소유자 ID 가 꼭 있어야 한다 (모든 사용자 범위만으로는 추가할 수 없다 — As(userId) 를 겹친다).
    /// </summary>
    private static string OwnerPrelude(EntityDef e, string? resultType, bool insert = false)
    {
        if (e.Owner is null) return "";
        var failure = resultType is null ? "Result.Failure(Error.Unauthorized())" : $"Result.Failure<{resultType}>(Error.Unauthorized())";
        var sb = new StringBuilder($"        var {DataOwnerVar} = owners.Current;{Nl}");
        sb.Append(insert
            ? $"        if ({DataOwnerVar}.UserId is not {{ }} {CurrentUserId}) return {failure};{Nl}"
            : $"        if ({DataOwnerVar}.IsAnonymous) return {failure};{Nl}");
        return sb.ToString();
    }

    /// <summary>SP 저장소 본문: 소유자가 없으면 식 본문, 있으면 소유자 확인 뒤 부르는 블록.</summary>
    private static string ProcBody(EntityDef e, string? dto, string call, bool insert = false)
        => e.Owner is null
            ? $"        => {call};{Nl}"
            : $"    {{{Nl}{OwnerPrelude(e, dto, insert)}        return await {call}.ConfigureAwait(false);{Nl}    }}{Nl}";

    /// <summary>거르기 매개변수 → SP 인자 값. 여러 값(in)은 쉼표로 이은 숫자 (비면 null).</summary>
    private string FilterProcValue(FilterParam p)
    {
        var arg = FilterArg(p);
        if (p.Kind != FilterParamKind.In) return arg;
        var number = p.Field.Type.Kind == TypeKind.Enum ? $"(({Type(CrudShape.Resolve(p.Field.Type, model), model)})v)" : "v";
        return $"{arg} is {{ Length: > 0 }} ? string.Join(\",\", {arg}.Select(v => {number}.ToString(System.Globalization.CultureInfo.InvariantCulture))) : null";
    }

    private string ServiceFile(DomainDef d, EntityDef e)
    {
        var ops = CrudShape.Ops(e).ToHashSet();
        var keyParam = KeyParams(e);
        var keyArgs = KeyArgs(e);
        const string ct = "CancellationToken cancellationToken = default";
        var hasSearch = CrudShape.SearchFields(e).Count > 0;
        var dto = Dto(e);
        var req = Request(e);
        var parents = CrudShape.ExistsFilters(e, model);

        var members = new List<(string Signature, string Body)>();
        if (ops.Contains(CrudOp.List))
        {
            var call = $"repository.ListAsync({(hasSearch ? "search, " : "")}{FilterArgs(e)}page, cancellationToken: cancellationToken)";
            members.Add(($"Task<Result<PagedResult<{dto}>>> ListAsync({(hasSearch ? "string? search, " : "")}{FilterParams(e)}PageRequest page, {ct})",
                parents.Count == 0
                    ? $"        => {call};{Nl}"
                    : $"    {{{Nl}{ParentChecks(parents, $"PagedResult<{dto}>")}        return await {call}.ConfigureAwait(false);{Nl}    }}{Nl}"));
        }
        if (HasOptions(e))
        {
            var label = CrudShape.OptionsField(e)!;
            var option = Option(e);
            var values = string.Join(", ", e.KeyFields.Append(label).Distinct().Select(f => $"x.{Prop(f)}"));
            members.Add(($"Task<Result<IReadOnlyList<{option}>>> ListOptionsAsync({FilterParams(e)}{ct})",
                $"    {{{Nl}" +
                ParentChecks(parents, $"IReadOnlyList<{option}>") +
                $"        var page = await repository.ListAsync({(hasSearch ? "null, " : "")}{FilterArgs(e)}new PageRequest(1, PageRequest.MaxSize), cancellationToken: cancellationToken).ConfigureAwait(false);{Nl}" +
                $"        if (!page.IsSuccess) return Result.Failure<IReadOnlyList<{option}>>(page.Error);{Nl}" +
                $"        if (page.Value.TotalCount > page.Value.Size){Nl}" +
                $"            return Result.Failure<IReadOnlyList<{option}>>(Error.Validation(NeoText.Get(\"neo.error.too_many_options\", page.Value.Size)));{Nl}" +
                $"        return Result.Success<IReadOnlyList<{option}>>([.. page.Value.Items.Select(x => new {option}({values}))]);{Nl}" +
                $"    }}{Nl}"));
        }
        if (ops.Contains(CrudOp.Get))
            members.Add(($"Task<Result<{dto}>> GetAsync({keyParam}, {ct})",
                $"        => repository.GetAsync({keyArgs}, cancellationToken: cancellationToken);{Nl}"));
        foreach (var u in CrudShape.Lookups(e))
        {
            var fields = u.Fields.Select(n => e.FindField(n)!).ToList();
            members.Add(($"Task<Result<{dto}>> Get{LookupSuffix(u)}Async({string.Join(", ", fields.Select(f => $"{Type(f.Type, model)} {Arg(f)}"))}, {ct})",
                $"        => repository.Get{LookupSuffix(u)}Async({string.Join(", ", fields.Select(Arg))}, cancellationToken: cancellationToken);{Nl}"));
        }
        if (ops.Contains(CrudOp.Insert))
            members.Add(($"Task<Result<{dto}>> CreateAsync({req} request, {ct})",
                $"    {{{Nl}" +
                $"        ArgumentNullException.ThrowIfNull(request);{Nl}" +
                $"        if (Validate(request) is {{ }} invalid) return invalid;{Nl}" +
                $"        var result = await repository.InsertAsync(request, cancellationToken: cancellationToken).ConfigureAwait(false);{Nl}" +
                $"        if (result.IsSuccess) OnCreated(result.Value);{Nl}" +
                $"        return result;{Nl}" +
                $"    }}{Nl}"));
        var version = e.RowVersion;
        var versionParam = version is null ? "" : $"long? {Arg(version)} = null, ";
        var versionArg = version is null ? "" : $"{Arg(version)}, ";
        if (ops.Contains(CrudOp.Update))
            members.Add(($"Task<Result<{dto}>> UpdateAsync({keyParam}, {req} request, {versionParam}{ct})",
                $"    {{{Nl}" +
                $"        ArgumentNullException.ThrowIfNull(request);{Nl}" +
                $"        if (Validate(request) is {{ }} invalid) return invalid;{Nl}" +
                $"        var result = await repository.UpdateAsync({keyArgs}, request, {versionArg}cancellationToken: cancellationToken).ConfigureAwait(false);{Nl}" +
                $"        if (result.IsSuccess) OnUpdated(result.Value);{Nl}" +
                $"        return result;{Nl}" +
                $"    }}{Nl}"));
        if (ops.Contains(CrudOp.Delete))
            members.Add(($"Task<Result> DeleteAsync({keyParam}, {versionParam}{ct})",
                $"    {{{Nl}" +
                $"        Error? veto = null;{Nl}" +
                $"        OnDeleting({keyArgs}, ref veto);{Nl}" +
                $"        if (veto is not null) return Result.Failure(veto);{Nl}" +
                $"        var result = await repository.DeleteAsync({keyArgs}, {versionArg}cancellationToken: cancellationToken).ConfigureAwait(false);{Nl}" +
                $"        if (result.IsSuccess) OnDeleted({keyArgs});{Nl}" +
                $"        return result;{Nl}" +
                $"    }}{Nl}"));

        var writes = ops.Contains(CrudOp.Insert) || ops.Contains(CrudOp.Update);
        var sb = new StringBuilder(Header(e.Location));
        sb.Append($"using {ContractsNs};{Nl}{(HasOptions(e) ? $"using Neo.Core.Localization;{Nl}" : "")}using Neo.Core.Paging;{Nl}using Neo.Core.Results;{Nl}{Nl}namespace {AppNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(e.Name)} 서비스 — 검증 · 훅을 거쳐 저장소를 부른다.</summary>{Nl}");
        sb.Append($"public interface I{e.Name}Service{Nl}{{{Nl}");
        sb.Append(string.Join(Nl, members.Select(m => $"    {m.Signature};{Nl}")));
        sb.Append($"}}{Nl}{Nl}");

        // 부모 확인 (filter 의 exists): 부모 저장소의 조회 (소유자 필드가 있으면 지금 범위의 행만)
        var ctor = string.Concat(parents.Select(p => p.Parent.Name).Distinct().Select(p => $", I{p}Repository {ParentRepository(p)}"));
        sb.Append($"/// <summary>훅(partial 메서드)은 손코드 partial 클래스에서 구현한다. 구현하지 않으면 컴파일러가 호출을 지운다.</summary>{Nl}");
        sb.Append($"internal sealed partial class {e.Name}Service(I{e.Name}Repository repository{ctor}) : I{e.Name}Service{Nl}{{{Nl}");
        foreach (var (signature, body) in members)
        {
            var isAsync = body.TrimStart().StartsWith('{');
            sb.Append($"    public {(isAsync ? "async " : "")}{signature}{Nl}{body}{Nl}");
        }

        if (writes)
        {
            sb.Append($"    private Error? Validate({req} request){Nl}    {{{Nl}");
            sb.Append($"        var errors = new ValidationErrors().AddDataAnnotations(request);{Nl}");
            sb.Append($"        OnValidate(request, errors);{Nl}");
            sb.Append($"        return errors.ToError();{Nl}    }}{Nl}{Nl}");
            sb.Append($"    /// <summary>요청 검증 규칙을 더한다 (DataAnnotations 검사 뒤). 오류가 있으면 400.</summary>{Nl}");
            sb.Append($"    partial void OnValidate({req} request, ValidationErrors errors);{Nl}{Nl}");
        }
        if (ops.Contains(CrudOp.Insert))
            sb.Append($"    partial void OnCreated({dto} created);{Nl}{Nl}");
        if (ops.Contains(CrudOp.Update))
            sb.Append($"    partial void OnUpdated({dto} updated);{Nl}{Nl}");
        if (ops.Contains(CrudOp.Delete))
        {
            sb.Append($"    /// <summary>삭제를 막으려면 veto 에 오류를 넣는다.</summary>{Nl}");
            sb.Append($"    partial void OnDeleting({keyParam}, ref Error? veto);{Nl}{Nl}");
            sb.Append($"    partial void OnDeleted({keyParam});{Nl}{Nl}");
        }
        sb.Length -= Nl.Length;
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private static string ParentRepository(string parent) => char.ToLowerInvariant(parent[0]) + parent[1..] + "Repository";

    /// <summary>
    /// 거르기 값으로 준 부모(<c>필드:exists</c>)가 없으면 (소유자 필드가 있으면 남의 부모도) 부모 조회의 NotFound (404) 를 그대로 돌려준다 —
    /// 없는 목록의 할일을 빈 목록 대신 404 로.
    /// </summary>
    private string ParentChecks(IReadOnlyList<(FieldDef Field, EntityDef Parent)> parents, string resultType)
    {
        var sb = new StringBuilder();
        foreach (var (field, parent) in parents)
        {
            var arg = FilterArg(new FilterParam(field, FilterParamKind.Equals, new FilterDef(field.Name, FilterOp.Exists)));
            var value = IsReference(CrudShape.Resolve(field.Type, model)) ? arg : $"{arg}.Value";
            sb.Append($"        if ({arg} is not null && await {ParentRepository(parent.Name)}.GetAsync({value}, cancellationToken: cancellationToken).ConfigureAwait(false) is {{ IsSuccess: false }} missing{parent.Name}){Nl}");
            sb.Append($"            return Result.Failure<{resultType}>(missing{parent.Name}.Error);{Nl}");
        }
        return sb.ToString();
    }

    private string ServicesFile(DomainDef d, IReadOnlyList<EntityDef> entities, bool hasProcs)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using Microsoft.Extensions.DependencyInjection;{Nl}using Microsoft.Extensions.DependencyInjection.Extensions;{Nl}");
        if (entities.Any(e => e.Owner is not null)) sb.Append($"using Neo.Core.Abstractions;{Nl}");
        if (HasSchemaVersion) sb.Append($"using Neo.Data.Procedures;{Nl}");
        sb.Append($"{Nl}namespace {CoreNs};{Nl}{Nl}");
        sb.Append($"internal static class {d.Name}GeneratedServiceCollectionExtensions{Nl}{{{Nl}");
        sb.Append(HasSchemaVersion
            ? $"    /// <summary>생성한 Repository · Service 등록 (이미 등록한 구현이 있으면 그대로 둔다) + 시작할 때 DB 스키마 버전 확인.</summary>{Nl}"
            : $"    /// <summary>생성한 Repository · Service 등록 (이미 등록한 구현이 있으면 그대로 둔다).</summary>{Nl}");
        sb.Append($"    internal static IServiceCollection Add{d.Name}Generated(this IServiceCollection services){Nl}    {{{Nl}");
        foreach (var e in entities)
        {
            sb.Append($"        services.TryAddScoped<I{e.Name}Repository, {e.Name}Repository>();{Nl}");
            sb.Append($"        services.TryAddScoped<I{e.Name}Service, {e.Name}Service>();{Nl}");
        }
        if (hasProcs) sb.Append($"        services.TryAddScoped<I{d.Name}StoredProcedures, {d.Name}StoredProcedures>();{Nl}");
        sb.Append(OwnerScopeRegistration(entities));
        if (HasSchemaVersion)
            sb.Append($"        services.AddNeoSchemaVersionCheck({d.Name}Schema.Version, sp => sp.GetRequiredService<{d.Name}DataSource>().ConnectionName);{Nl}");
        sb.Append($"        return services;{Nl}    }}{Nl}}}{Nl}");
        return sb.ToString();
    }

    /// <summary>소유자 필드 엔티티의 저장소가 쓰는 소유자 범위 (AddNeoCore 가 이미 넣었으면 그대로).</summary>
    private static string OwnerScopeRegistration(IReadOnlyList<EntityDef> entities)
        => entities.Any(e => e.Owner is not null) ? $"        services.TryAddScoped<IOwnerScope, OwnerScope>();{Nl}" : "";

    /// <summary>서비스 레이아웃 — Application: 생성한 Service 등록. 손코드 Add&lt;이름&gt;Application 에서 부른다.</summary>
    private string ApplicationServicesFile(DomainDef d, IReadOnlyList<EntityDef> entities)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append(Usings("Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.DependencyInjection.Extensions"));
        sb.Append($"{Nl}namespace {AppNs};{Nl}{Nl}");
        sb.Append($"internal static class {d.Name}GeneratedServiceCollectionExtensions{Nl}{{{Nl}");
        sb.Append($"    /// <summary>생성한 Service 등록 (이미 등록한 구현이 있으면 그대로 둔다). 저장소는 Infrastructure 의 Add{d.Name}GeneratedInfrastructure 가 등록한다.</summary>{Nl}");
        sb.Append($"    internal static IServiceCollection Add{d.Name}GeneratedApplication(this IServiceCollection services){Nl}    {{{Nl}");
        foreach (var e in entities)
            sb.Append($"        services.TryAddScoped<I{e.Name}Service, {e.Name}Service>();{Nl}");
        sb.Append($"        return services;{Nl}    }}{Nl}}}{Nl}");
        return sb.ToString();
    }

    /// <summary>서비스 레이아웃 — Infrastructure: 생성한 Repository · 손으로 쓴 SP 연결 등록 (+ 스키마 버전 확인). 손코드 Add&lt;이름&gt;Infrastructure 에서 부른다.</summary>
    private string InfrastructureServicesFile(DomainDef d, IReadOnlyList<EntityDef> entities, bool hasProcs)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append(Usings([
            "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.DependencyInjection.Extensions", AppNs,
            .. HasSchemaVersion ? new[] { "Neo.Data.Procedures" } : [],
            .. entities.Any(e => e.Owner is not null) ? new[] { "Neo.Core.Abstractions" } : []]));
        sb.Append($"{Nl}namespace {InfraNs};{Nl}{Nl}");
        sb.Append($"internal static class {d.Name}GeneratedServiceCollectionExtensions{Nl}{{{Nl}");
        sb.Append(IsEf
            ? $"    /// <summary>생성한 EF Repository 등록 (이미 등록한 구현이 있으면 그대로 둔다). DbContext 는 손코드의 EF 공급자 등록(AddNeoSqlServer 등)이 넣는다.</summary>{Nl}"
            : HasSchemaVersion
                ? $"    /// <summary>생성한 Repository 등록 (이미 등록한 구현이 있으면 그대로 둔다) + 시작할 때 DB 스키마 버전 확인. 연결 이름({d.Name}DataSource)은 손코드가 등록한다.</summary>{Nl}"
                : $"    /// <summary>생성한 Repository 등록 (이미 등록한 구현이 있으면 그대로 둔다). 연결 이름({d.Name}DataSource)은 손코드가 등록한다.</summary>{Nl}");
        sb.Append($"    internal static IServiceCollection Add{d.Name}GeneratedInfrastructure(this IServiceCollection services){Nl}    {{{Nl}");
        foreach (var e in entities)
            sb.Append($"        services.TryAddScoped<I{e.Name}Repository, {e.Name}Repository>();{Nl}");
        if (hasProcs) sb.Append($"        services.TryAddScoped<I{d.Name}StoredProcedures, {d.Name}StoredProcedures>();{Nl}");
        sb.Append(OwnerScopeRegistration(entities));
        if (HasSchemaVersion)
            sb.Append($"        services.AddNeoSchemaVersionCheck({d.Name}Schema.Version, sp => sp.GetRequiredService<{d.Name}DataSource>().ConnectionName);{Nl}");
        sb.Append($"        return services;{Nl}    }}{Nl}}}{Nl}");
        return sb.ToString();
    }

    /// <summary>
    /// &lt;도메인&gt;Schema: 이 패키지가 기대하는 DB 스키마 버전 (엔진별 생성 DB 스크립트의 해시)과 버전 프로시저 기술자.
    /// DB 쪽은 같은 해시를 돌려주는 usp&lt;도메인&gt;SchemaVersion / usp_&lt;도메인&gt;_schema_version 이 함께 배포된다.
    /// </summary>
    private string SchemaFile(DomainDef d)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using Neo.Data;{Nl}using Neo.Data.Procedures;{Nl}{Nl}namespace {InfraNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} 도메인의 DB 스키마 버전 — 시작할 때 DB 의 버전 프로시저와 비교한다 (docs/ENTITY_CODEGEN.md §10.2).</summary>{Nl}");
        sb.Append($"public static class {d.Name}Schema{Nl}{{{Nl}");
        sb.Append($"    /// <summary>usp{d.Name}{SchemaVersionEmitter.ProcName} — 결과 열 {SchemaVersionEmitter.Column} 하나.</summary>{Nl}");
        sb.Append($"    public static readonly ProcedureCall VersionCall = new(\"{d.Name}\", \"{SchemaVersionEmitter.ProcName}\", \"{d.Schema}\", [], {d.Name}Procedures.Errors);{Nl}{Nl}");
        sb.Append($"    /// <summary>엔진별 기대 버전 (그 엔진용으로 생성한 테이블 · CRUD 스크립트의 해시).</summary>{Nl}");
        sb.Append($"    public static readonly SchemaVersion Version = new(\"{d.Name}\", VersionCall, new Dictionary<DbProvider, string>{Nl}    {{{Nl}");
        foreach (var (engine, hash) in schemaVersions!.OrderBy(x => x.Key))
            sb.Append($"        [DbProvider.{Provider(engine)}] = \"{hash}\",{Nl}");
        sb.Append($"    }});{Nl}}}{Nl}");
        return sb.ToString();
    }

    // ───────────────────────── web ─────────────────────────

    private string ApiFile(DomainDef d, EntityDef e)
    {
        var ops = CrudShape.Ops(e).ToHashSet();
        var api = e.Api!;
        var dto = Dto(e);
        var req = Request(e);
        var routes = $"{d.Name}Routes";
        var keyRoute = KeyRoute(e);
        var keyArg = KeyParams(e);
        var keyArgs = KeyArgs(e);
        var hasSearch = CrudShape.SearchFields(e).Count > 0;
        var conflict = e.Uniques.Count > 0;
        var parentMissing = CrudShape.ExistsFilters(e, model).Count > 0 ? ".ProducesProblem(StatusCodes.Status404NotFound)" : "";
        // 동시성 토큰을 응답에 내보내면: GET · POST 는 ETag 헤더, PUT · DELETE 는 If-Match 헤더 (없거나 * 면 검사하지 않는다 — ifMatch="required" 면 428)
        var version = e.RowVersion is { } v && v.Api.HasFlag(ApiAccess.Read) ? v : null;
        var required = version is not null && api.IfMatchRequired;
        var etag = version is null ? "" : $", x => x.{Prop(version)}";
        var ifMatch = version is null ? "" : "[FromHeader(Name = \"If-Match\")] string? ifMatch, ";
        var precondition = version is null ? "" : ".ProducesProblem(StatusCodes.Status412PreconditionFailed)" + (required ? ".ProducesProblem(StatusCodes.Status428PreconditionRequired)" : "");
        var createdLocation = $"$\"/{{{routes}.{e.Name}({string.Join(", ", e.KeyFields.Select(k => $"result.Value.{Prop(k)}"))})}}\"";

        var sb = new StringBuilder(Header(e.Location));
        sb.Append($"using Microsoft.AspNetCore.Builder;{Nl}using Microsoft.AspNetCore.Http;{Nl}{(version is null ? "" : $"using Microsoft.AspNetCore.Mvc;{Nl}")}using Microsoft.AspNetCore.Routing;{Nl}");
        sb.Append($"using {ContractsNs};{Nl}{AppUsing}using Neo.Core.Paging;{Nl}using Neo.Web.Errors;{Nl}{Nl}namespace {WebNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(e.Name)} REST API. WithName = OpenAPI operationId (orval 훅 이름).</summary>{Nl}");
        sb.Append($"public static class {e.Name}Api{Nl}{{{Nl}");
        sb.Append($"    /// <summary>엔드포인트를 등록하고 그룹을 돌려준다 — 손코드 엔드포인트를 같은 그룹에 더할 수 있다.</summary>{Nl}");
        sb.Append($"    public static RouteGroupBuilder Map{e.Name}Api(this IEndpointRouteBuilder app){Nl}    {{{Nl}");
        sb.Append($"        var group = app.MapGroup({routes}.{Plural(e)}).WithTags(\"{Plural(e)}\");{Nl}");

        if (ops.Contains(CrudOp.List))
        {
            sb.Append($"{Nl}        group.MapGet(\"\", async ({(hasSearch ? "string? q, " : "")}{FilterParams(e)}int? page, int? size, I{e.Name}Service service, HttpContext http, CancellationToken ct){Nl}");
            sb.Append($"            => NeoResults.From(await service.ListAsync({(hasSearch ? "q, " : "")}{FilterArgs(e)}new PageRequest(page ?? 1, size ?? 20), ct), http)){Nl}");
            sb.Append($"            .WithName(\"Get{Plural(e)}\"){Access(api.Read)}{Nl}");
            sb.Append($"            .Produces<PagedResult<{dto}>>().ProducesValidationProblem(){parentMissing}{Problems(api.Read)};{Nl}");
        }
        if (HasOptions(e))
        {
            sb.Append($"{Nl}        // 드롭다운: 키와 표시 필드만, 페이지 없이 (최대 {CrudShape.MaxOptions}건 — 넘으면 400){Nl}");
            sb.Append($"        group.MapGet(\"options\", async ({FilterParams(e)}I{e.Name}Service service, HttpContext http, CancellationToken ct){Nl}");
            sb.Append($"            => NeoResults.From(await service.ListOptionsAsync({FilterArgs(e)}ct), http)){Nl}");
            sb.Append($"            .WithName(\"Get{e.Name}Options\"){Access(api.Read)}{Nl}");
            sb.Append($"            .Produces<IReadOnlyList<{Option(e)}>>().ProducesValidationProblem(){parentMissing}{Problems(api.Read)};{Nl}");
        }
        if (ops.Contains(CrudOp.Get))
        {
            sb.Append($"{Nl}        group.MapGet(\"{keyRoute}\", async ({keyArg}, I{e.Name}Service service, HttpContext http, CancellationToken ct){Nl}");
            sb.Append($"            => NeoResults.From(await service.GetAsync({keyArgs}, ct), http{etag})){Nl}");
            sb.Append($"            .WithName(\"Get{e.Name}\"){Access(api.Read)}{Nl}");
            sb.Append($"            .Produces<{dto}>().ProducesProblem(StatusCodes.Status404NotFound){Problems(api.Read)};{Nl}");
        }
        foreach (var u in CrudShape.Lookups(e))
        {
            var fields = u.Fields.Select(n => e.FindField(n)!).ToList();
            var template = $"{LookupRoute(u)}/{string.Join("/", fields.Select(f => $"{{{Arg(f).TrimStart('@')}{Constraint(f)}}}"))}";
            sb.Append($"{Nl}        group.MapGet(\"{template}\", async ({string.Join(", ", fields.Select(f => $"{Type(f.Type, model)} {Arg(f)}"))}, I{e.Name}Service service, HttpContext http, CancellationToken ct){Nl}");
            sb.Append($"            => NeoResults.From(await service.Get{LookupSuffix(u)}Async({string.Join(", ", fields.Select(Arg))}, ct), http{etag})){Nl}");
            sb.Append($"            .WithName(\"Get{e.Name}{LookupSuffix(u)}\"){Access(api.Read)}{Nl}");
            sb.Append($"            .Produces<{dto}>().ProducesProblem(StatusCodes.Status404NotFound){Problems(api.Read)};{Nl}");
        }

        if (ApiWrites(e))
        {
            if (ops.Contains(CrudOp.Insert))
            {
                sb.Append($"{Nl}        group.MapPost(\"\", async ({req} request, I{e.Name}Service service, HttpContext http, CancellationToken ct) =>{Nl}");
                sb.Append($"        {{{Nl}");
                sb.Append($"            var result = await service.CreateAsync(request, ct);{Nl}");
                if (version is null)
                {
                    sb.Append($"            return result.IsSuccess{Nl}");
                    sb.Append($"                ? Results.Created({createdLocation}, result.Value){Nl}");
                    sb.Append($"                : NeoResults.Problem(result.Error, http);{Nl}");
                }
                else
                {
                    sb.Append($"            if (!result.IsSuccess) return NeoResults.Problem(result.Error, http);{Nl}");
                    sb.Append($"            NeoResults.SetETag(http, result.Value.{Prop(version)});{Nl}");
                    sb.Append($"            return Results.Created({createdLocation}, result.Value);{Nl}");
                }
                sb.Append($"        }}){Nl}");
                sb.Append($"            .WithName(\"Create{e.Name}\"){Access(api.Write)}{Nl}");
                sb.Append($"            .Produces<{dto}>(StatusCodes.Status201Created).ProducesValidationProblem(){(conflict ? ".ProducesProblem(StatusCodes.Status409Conflict)" : "")}{Problems(api.Write)};{Nl}");
            }
            if (ops.Contains(CrudOp.Update))
            {
                sb.Append($"{Nl}        group.MapPut(\"{keyRoute}\", async ({keyArg}, {req} request, {ifMatch}I{e.Name}Service service, HttpContext http, CancellationToken ct){Nl}");
                if (version is null)
                {
                    sb.Append($"            => NeoResults.From(await service.UpdateAsync({keyArgs}, request, ct), http)){Nl}");
                }
                else
                {
                    sb.Append(required ? $"            => !NeoResults.HasIfMatchVersion(ifMatch) ? NeoResults.PreconditionRequired(http){Nl}            : NeoResults.TryParseIfMatch(ifMatch, out var version){Nl}" : $"            => NeoResults.TryParseIfMatch(ifMatch, out var version){Nl}");
                    sb.Append($"                ? NeoResults.From(await service.UpdateAsync({keyArgs}, request, version, ct), http{etag}){Nl}");
                    sb.Append($"                : NeoResults.InvalidIfMatch(http)){Nl}");
                }
                sb.Append($"            .WithName(\"Update{e.Name}\"){Access(api.Write)}{Nl}");
                sb.Append($"            .Produces<{dto}>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound){(conflict ? ".ProducesProblem(StatusCodes.Status409Conflict)" : "")}{precondition}{Problems(api.Write)};{Nl}");
            }
            if (ops.Contains(CrudOp.Delete))
            {
                sb.Append($"{Nl}        group.MapDelete(\"{keyRoute}\", async ({keyArg}, {ifMatch}I{e.Name}Service service, HttpContext http, CancellationToken ct){Nl}");
                if (version is null)
                {
                    sb.Append($"            => NeoResults.From(await service.DeleteAsync({keyArgs}, ct), http)){Nl}");
                }
                else
                {
                    sb.Append(required ? $"            => !NeoResults.HasIfMatchVersion(ifMatch) ? NeoResults.PreconditionRequired(http){Nl}            : NeoResults.TryParseIfMatch(ifMatch, out var version){Nl}" : $"            => NeoResults.TryParseIfMatch(ifMatch, out var version){Nl}");
                    sb.Append($"                ? NeoResults.From(await service.DeleteAsync({keyArgs}, version, ct), http){Nl}");
                    sb.Append($"                : NeoResults.InvalidIfMatch(http)){Nl}");
                }
                sb.Append($"            .WithName(\"Delete{e.Name}\"){Access(api.Write)}{Nl}");
                sb.Append($"            .Produces(StatusCodes.Status204NoContent){(version is null ? "" : ".ProducesValidationProblem()")}.ProducesProblem(StatusCodes.Status404NotFound){precondition}{Problems(api.Write)};{Nl}");
            }
        }

        sb.Append($"{Nl}        return group;{Nl}    }}{Nl}}}{Nl}");
        return sb.ToString();
    }

    private string Constraint(FieldDef f) => CrudShape.Resolve(f.Type, model).Kind switch
    {
        TypeKind.Int32 or TypeKind.Int16 or TypeKind.UInt8 when f.Type.Kind != TypeKind.Enum => ":int",
        TypeKind.Int64 => ":long",
        TypeKind.Guid => ":guid",
        _ => "",
    };

    private static string Access(AccessRule rule) => rule.Kind switch
    {
        "public" => ".AllowAnonymous()",
        "policy" => $".RequireAuthorization(\"{rule.Policy}\")",
        _ => ".RequireAuthorization()",
    };

    private static string Problems(AccessRule rule) => rule.Kind switch
    {
        "public" => "",
        "policy" => ".ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)",
        _ => ".ProducesProblem(StatusCodes.Status401Unauthorized)",
    };
}
