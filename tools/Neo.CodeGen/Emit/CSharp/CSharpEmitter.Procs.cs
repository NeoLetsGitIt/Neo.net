using System.Text;
using System.Text.RegularExpressions;
using Neo.CodeGen.Loading;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;
using static Neo.CodeGen.Emit.CSharp.CSharpSyntax;

namespace Neo.CodeGen.Emit.CSharp;

/// <summary>
/// 손으로 쓴 SP 연결(&lt;Proc&gt;)의 C# 출력 (docs/ENTITY_CODEGEN.md §6.3):
/// <list type="bullet">
/// <item>contracts — 결과 레코드 · 요청 본문(body Bind) · &lt;도메인&gt;Routes 의 경로</item>
/// <item>core — ProcedureCall 기술자 · I&lt;도메인&gt;StoredProcedures (모든 입력 파라미터를 받는 메서드 — 워커 등이 HTTP 없이 부른다)</item>
/// <item>web — Map&lt;도메인&gt;ProcedureApi (Bind 한 파라미터만 요청에서 받는다)</item>
/// </list>
/// 파라미터 · OUTPUT 은 .sql 시그니처에서 온다. 기본값이 있는 파라미터는 null 이면 보내지 않아 SP 기본값이 적용된다.
/// </summary>
public sealed partial class CSharpEmitter
{
    private enum ProcShape
    {
        None,
        Outputs,
        Row,
        Rows,
    }

    private sealed record ProcInput(ProcParameterSignature Sp, string Logical, string Arg, bool Required);

    /// <summary>시그니처와 이어진 Proc 하나.</summary>
    private sealed record BoundProc(DomainDef Domain, ProcDef Def, ProcSignature Sp)
    {
        /// <summary>기술자 이름 = SP 이름에서 usp + 도메인을 뺀 것 (uspConfigGetValue → GetValue).</summary>
        public string Member
        {
            get
            {
                var prefix = "usp" + Domain.Name;
                if (Def.Ref.Length > prefix.Length && Def.Ref.StartsWith(prefix, StringComparison.Ordinal) && char.IsUpper(Def.Ref[prefix.Length]))
                    return Def.Ref[prefix.Length..];
                return Def.Ref.StartsWith("usp", StringComparison.Ordinal) && Def.Ref.Length > 3 ? Def.Ref[3..] : Def.Ref;
            }
        }

        /// <summary>dialect 기본 규칙(usp + 도메인 + 이름)으로 이름이 나오면 true, 아니면 NameOverrides 가 필요하다.</summary>
        public bool UsesConvention => Def.Ref == $"usp{Domain.Name}{Member}";

        /// <summary>C# 메서드 · operationId 이름.</summary>
        public string Op => Def.Name ?? Member;

        public bool HasApi => Def.ApiMethod is not null;

        public ProcShape Shape => Def.Result switch
        {
            { Many: true } => ProcShape.Rows,
            not null => ProcShape.Row,
            _ => Outputs.Any() ? ProcShape.Outputs : ProcShape.None,
        };

        /// <summary>C# 에서 다루는 파라미터 (exclude 를 뺀 것 — 뺀 파라미터는 보내지 않아 SP 기본값이 쓰인다).</summary>
        public IEnumerable<ProcParameterSignature> Parameters => Sp.Parameters.Where(p => !Def.Exclude.Contains(p.Name));

        public IEnumerable<ProcParameterSignature> Outputs => Parameters.Where(p => p.Output);

        /// <summary>입력 파라미터: 기본값 없는 것(필수) 먼저, 그다음 기본값 있는 것 — 각각 SP 순서.</summary>
        public IReadOnlyList<ProcInput> Inputs =>
        [
            .. Parameters.Where(p => !p.Output)
                .Select(p => new ProcInput(p, Naming.ToSnake(p.Name), Identifier(char.ToLowerInvariant(p.Name[0]) + p.Name[1..]), !p.HasDefault))
                .OrderBy(p => p.Required ? 0 : 1),
        ];

        public IReadOnlyList<BindDef> BodyBinds => [.. Def.Binds.Where(b => b.From == BindSource.Body)];

        /// <summary>body Bind 가 있으면 요청 본문 클래스 이름.</summary>
        public string? Request => HasApi && BodyBinds.Count > 0 ? $"{Op}Request" : null;

        /// <summary>결과 레코드 이름 (Column · OUTPUT). entity 결과는 그 Dto.</summary>
        public string? ResultRecord => Def.Result switch
        {
            { Entity: not null } => null,
            { } r => r.Name ?? $"{Op}Result",
            _ => Shape == ProcShape.Outputs ? $"{Op}Result" : null,
        };

        public string? ResultItem => Def.Result is { Entity: { } entity } ? $"{entity}Dto" : ResultRecord;

        /// <summary>메서드가 돌려주는 Result 의 형식 인자 (결과가 없으면 null → Task&lt;Result&gt;).</summary>
        public string? ResultType => Shape switch
        {
            ProcShape.Rows => $"IReadOnlyList<{ResultItem}>",
            ProcShape.None => null,
            _ => ResultItem,
        };
    }

    private List<BoundProc> BoundProcs(DomainDef domain)
        => signatures is null ? [] :
        [
            .. domain.Procs
                .Where(p => signatures.ContainsKey(p.Ref))
                .Select(p => new BoundProc(domain, p, signatures[p.Ref])),
        ];

    private string ParamType(ProcParameterSignature p, bool nullable) => Type(p.Type!, model) + (nullable ? "?" : "");

    private static string ProcTail(bool transaction)
        => transaction ? "DbTransaction? transaction = null, CancellationToken cancellationToken = default" : "CancellationToken cancellationToken = default";

    // ───────────────────────── contracts ─────────────────────────

    private IEnumerable<GeneratedFile> ProcContractFiles(IReadOnlyList<BoundProc> procs)
    {
        var records = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in procs)
        {
            if (p.ResultRecord is { } record && records.Add(record))
                yield return File(ContractsOutput, record, p.Shape == ProcShape.Outputs ? OutputRecordFile(p) : RowRecordFile(p));
            if (p.Request is { } request)
                yield return File(ContractsOutput, request, ProcRequestFile(p));
        }
    }

    private string RowRecordFile(BoundProc p)
    {
        var columns = p.Def.Result!.Columns;
        var sb = new StringBuilder(Header(p.Def.Result.Location));
        sb.Append($"namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(p.Def.Ref)} 결과 행.</summary>{Nl}");
        foreach (var c in columns.Where(c => c.Description is not null))
            sb.Append($"/// <param name=\"{Naming.ToPascal(c.Name)}\">{Doc(c.Description!)}</param>{Nl}");
        sb.Append($"public sealed record {p.ResultRecord}({Nl}");
        sb.Append(string.Join($",{Nl}", columns.Select(c => $"    {Type(c.Type, model)}{(c.Nullable ? "?" : "")} {Naming.ToPascal(c.Name)}")));
        sb.Append($");{Nl}");
        return sb.ToString();
    }

    private string OutputRecordFile(BoundProc p)
    {
        var sb = new StringBuilder(Header(p.Def.Location));
        sb.Append($"namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(p.Def.Ref)} 의 OUTPUT 파라미터 (NULL 이면 null).</summary>{Nl}");
        sb.Append($"public sealed record {p.ResultRecord}({Nl}");
        sb.Append(string.Join($",{Nl}", p.Outputs.Select(o => $"    {ParamType(o, nullable: true)} {o.Name}")));
        sb.Append($");{Nl}");
        return sb.ToString();
    }

    private string ProcRequestFile(BoundProc p)
    {
        var body = p.BodyBinds.Select(b => p.Inputs.Single(i => i.Sp.Name == b.Param)).ToList();
        var sb = new StringBuilder(Header(p.Def.Location));
        sb.Append($"using System.ComponentModel.DataAnnotations;{Nl}{Nl}namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(p.Op)} 요청 본문 ({Doc(p.Def.Ref)}). null 인 선택 값은 보내지 않아 SP 기본값이 적용된다.</summary>{Nl}");
        sb.Append($"public sealed class {p.Request}{Nl}{{{Nl}");
        foreach (var i in body)
        {
            var type = CrudShape.Resolve(i.Sp.Type!, model);
            if (i.Required && IsReference(type)) sb.Append($"    [Required(AllowEmptyStrings = true)]{Nl}");
            if (type.Kind is TypeKind.String or TypeKind.SysName && type.Length is > 0 and var length) sb.Append($"    [StringLength({length})]{Nl}");
            var initializer = i.Required && type.Kind is TypeKind.String or TypeKind.SysName ? " = string.Empty;" : "";
            sb.Append($"    public {ParamType(i.Sp, !i.Required)} {i.Sp.Name} {{ get; set; }}{initializer}{Nl}{Nl}");
        }
        sb.Length -= Nl.Length;
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private string ProcRoutes(IReadOnlyList<BoundProc> procs)
    {
        var sb = new StringBuilder();
        foreach (var p in procs)
        {
            var route = $"{RoutePrefix(p.Domain)}/{p.Def.ApiPath}";
            var placeholders = RoutePlaceholder().Matches(route).Select(m => m.Groups[1].Value).ToList();
            sb.Append($"{Nl}    /// <summary>{Doc(p.Def.ApiMethod!)} — {Doc(p.Def.Ref)}</summary>{Nl}");
            if (placeholders.Count == 0)
            {
                sb.Append($"    public const string {p.Op} = \"{route}\";{Nl}");
                continue;
            }

            var args = placeholders.Select(name => p.Inputs.Single(i => string.Equals(i.Sp.Name, name, StringComparison.OrdinalIgnoreCase))).ToList();
            var path = RoutePlaceholder().Replace(route, m =>
            {
                var input = args.Single(i => string.Equals(i.Sp.Name, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
                return "{" + (IsReference(CrudShape.Resolve(input.Sp.Type!, model)) ? $"Uri.EscapeDataString({input.Arg})" : input.Arg) + "}";
            });
            sb.Append($"    public static string {p.Op}({string.Join(", ", args.Select(i => $"{ParamType(i.Sp, false)} {i.Arg}"))}){Nl}");
            sb.Append($"        => string.Create(CultureInfo.InvariantCulture, $\"{path}\");{Nl}");
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9]*)(:[^}]*)?\}")]
    private static partial Regex RoutePlaceholder();

    // ───────────────────────── core ─────────────────────────

    private string ProcDescriptor(DomainDef d, BoundProc p)
    {
        var parameters = p.Parameters.Select(x =>
            $"new(\"{Naming.ToSnake(x.Name)}\", {ProcParamType(x.Type!, model)}{(x.Output ? ", Direction: ProcParamDirection.Output" : "")})").ToList();
        var list = parameters.Count == 0 ? "[]" : $"[{Nl}{string.Join($",{Nl}", parameters.Select(x => "            " + x))},{Nl}        ]";

        // 엔진별 이름: SQL Server 는 ref, 다른 엔진은 <Engine name> 또는 ref 의 snake_case (dialect 규칙과 다를 때만 적는다)
        var names = new List<string>();
        if (!p.UsesConvention) names.Add($"[DbProvider.SqlServer] = \"[{d.Schema}].[{p.Def.Ref}]\"");
        var convention = $"usp_{Naming.ToSnake(d.Name)}_{Naming.ToSnake(p.Member)}";
        foreach (var engine in OtherEngines)
        {
            var name = p.Def.Engines.FirstOrDefault(x => x.Engine == engine)?.Name ?? Naming.ToSnake(p.Def.Ref);
            if (name != convention) names.Add($"[DbProvider.{Provider(engine)}] = \"{name}\"");
        }

        // <Engine result="row"> : OUTPUT 대신 결과 행 하나 (없으면 NotFound). map 은 열=SQL Server 파라미터
        var rows = new List<string>();
        var outputs = p.Parameters.Where(x => x.Output).Select(x => Naming.ToSnake(x.Name)).ToList();
        foreach (var engine in p.Def.Engines.Where(x => x.Result == ProcResultShape.Row && x.Engine != Engine.SqlServer))
        {
            var columns = outputs.ToDictionary(o => o, o => o);
            foreach (var (column, param) in engine.Map) columns[Naming.ToSnake(param)] = column;
            var pairs = string.Join(", ", columns.Select(c => $"[\"{c.Key}\"] = \"{c.Value}\""));
            rows.Add($"[DbProvider.{Provider(engine.Engine)}] = new Dictionary<string, string> {{ {pairs} }}");
        }

        var init = new List<string>();
        if (names.Count > 0)
            init.Add($"        NameOverrides = new Dictionary<DbProvider, string>{Nl}        {{{Nl}{string.Join($",{Nl}", names.Select(n => "            " + n))},{Nl}        }},");
        if (rows.Count > 0)
            init.Add($"        RowOutputs = new Dictionary<DbProvider, IReadOnlyDictionary<string, string>>{Nl}        {{{Nl}{string.Join($",{Nl}", rows.Select(n => "            " + n))},{Nl}        }},");
        var initializer = init.Count == 0 ? "" : $"{Nl}    {{{Nl}{string.Join(Nl, init)}{Nl}    }}";

        return $"{Nl}    /// <summary>{p.Def.Ref} (손으로 쓴 SP — 시그니처는 .sql 에서 읽었다)</summary>{Nl}" +
               $"    public static readonly ProcedureCall {p.Member} = new({Nl}" +
               $"        \"{d.Name}\", \"{p.Member}\", \"{d.Schema}\",{Nl}" +
               $"        {list},{Nl}" +
               $"        Errors, \"{p.Op}\"){initializer};{Nl}";
    }

    private static readonly Engine[] OtherEngines = [Engine.PostgreSql, Engine.MySql, Engine.MariaDb];

    private static string Provider(Engine engine) => engine switch
    {
        Engine.SqlServer => "SqlServer",
        Engine.PostgreSql => "PostgreSql",
        Engine.MySql => "MySql",
        _ => "MariaDb",
    };

    private IReadOnlyList<GeneratedFile> StoredProceduresFiles(DomainDef d, IReadOnlyList<BoundProc> procs)
    {
        var procsClass = $"{d.Name}Procedures";
        var members = new List<(string Signature, string Body, string? Doc)>();
        foreach (var p in procs)
        {
            var result = p.ResultType is { } t ? $"Task<Result<{t}>>" : "Task<Result>";
            var inputs = p.Inputs;
            var parameters = inputs.Select(i => i.Required ? $"{ParamType(i.Sp, false)} {i.Arg}" : $"{ParamType(i.Sp, true)} {i.Arg} = null");
            var signature = $"{result} {p.Op}Async({string.Join(", ", parameters.Append(ProcTail(transaction: true)))})";

            var body = new StringBuilder($"    {{{Nl}");
            var required = inputs.Where(i => i.Required).Select(i => $"[\"{i.Logical}\"] = {i.Arg}").ToList();
            body.Append(required.Count == 0 ? $"        var args = new ProcArgs();{Nl}" : $"        var args = new ProcArgs {{ {string.Join(", ", required)} }};{Nl}");
            foreach (var i in inputs.Where(i => !i.Required))
                body.Append($"        if ({i.Arg} is not null) args[\"{i.Logical}\"] = {i.Arg};{Nl}");

            var call = $"{procsClass}.{p.Member}, args";
            var options = "source.Options(transaction), cancellationToken";
            switch (p.Shape)
            {
                case ProcShape.Rows:
                    body.Append($"        return await executor.QueryAsync({call}, {Mapper(p)}, {options}).ConfigureAwait(false);{Nl}");
                    break;
                case ProcShape.Row:
                    body.Append($"        return await executor.QuerySingleAsync({call}, {Mapper(p)}, {options}).ConfigureAwait(false);{Nl}");
                    break;
                case ProcShape.Outputs:
                    body.Append($"        var result = await executor.ExecuteAsync({call}, {options}).ConfigureAwait(false);{Nl}");
                    body.Append($"        return result.IsSuccess{Nl}");
                    body.Append($"            ? Result.Success(new {p.ResultRecord}({string.Join(", ", p.Outputs.Select(o => $"args.Get<{ParamType(o, true)}>(\"{Naming.ToSnake(o.Name)}\")"))})){Nl}");
                    body.Append($"            : Result.Failure<{p.ResultRecord}>(result.Error);{Nl}");
                    break;
                default:
                    body.Append($"        return await executor.ExecuteAsync({call}, {options}).ConfigureAwait(false);{Nl}");
                    break;
            }
            body.Append($"    }}{Nl}");
            members.Add((signature, body.ToString(), p.Def.Description ?? p.Def.Ref));

            if (p.Request is { } request)
            {
                var others = p.Def.Binds.Where(b => b.From != BindSource.Body).Select(b => inputs.Single(i => i.Sp.Name == b.Param)).ToList();
                var head = others.Select(i => $"{ParamType(i.Sp, !i.Required)} {i.Arg}").Append($"{request} request").Append(ProcTail(transaction: false));
                var named = others.Select(i => $"{i.Arg.TrimStart('@')}: {i.Arg}")
                    .Concat(p.BodyBinds.Select(b => inputs.Single(i => i.Sp.Name == b.Param)).Select(i => $"{i.Arg.TrimStart('@')}: request.{i.Sp.Name}"))
                    .Append("cancellationToken: cancellationToken");
                members.Add(($"{result} {p.Op}Async({string.Join(", ", head)})",
                    $"    {{{Nl}" +
                    $"        ArgumentNullException.ThrowIfNull(request);{Nl}" +
                    $"        if (new ValidationErrors().AddDataAnnotations(request).ToError() is {{ }} invalid) return invalid;{Nl}" +
                    $"        return await {p.Op}Async({string.Join(", ", named)}).ConfigureAwait(false);{Nl}" +
                    $"    }}{Nl}",
                    $"요청 본문을 검사(DataAnnotations)한 뒤 {p.Def.Ref} 를 부른다."));
            }
        }

        var contract = new StringBuilder();
        contract.Append($"/// <summary>{Doc(d.Name)} 도메인의 손으로 쓴 저장 프로시저. 기본값이 있는 인자는 null 이면 보내지 않는다 (SP 기본값). transaction 을 넘기면 그 안에서 실행한다.</summary>{Nl}");
        contract.Append($"public interface I{d.Name}StoredProcedures{Nl}{{{Nl}");
        contract.Append(string.Join(Nl, members.Select(m => $"    /// <summary>{Doc(m.Doc!)}</summary>{Nl}    {m.Signature};{Nl}")));
        contract.Append($"}}{Nl}");

        var sb = new StringBuilder();
        sb.Append($"internal sealed partial class {d.Name}StoredProcedures(IProcedureExecutor executor, {d.Name}DataSource source) : I{d.Name}StoredProcedures{Nl}{{{Nl}");
        foreach (var (signature, body, _) in members)
            sb.Append($"    public async {signature}{Nl}{body}{Nl}");

        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in procs.Where(p => p.Def.Result is { Entity: null } && mapped.Add(p.ResultRecord!)))
        {
            var columns = p.Def.Result!.Columns;
            sb.Append($"    private static {p.ResultRecord} Map{p.ResultRecord}(DbDataReader r){Nl}    {{{Nl}");
            for (var i = 0; i < columns.Count; i++)
                sb.Append($"        var o{i} = r.GetOrdinal(\"{columns[i].Name}\");{Nl}");
            sb.Append($"        return new({Nl}");
            sb.Append(string.Join($",{Nl}", columns.Select((c, i) => $"            {Read(c.Type, c.Nullable, model, $"o{i}")}")));
            sb.Append($");{Nl}    }}{Nl}{Nl}");
        }
        sb.Length -= Nl.Length;
        sb.Append($"}}{Nl}");

        if (!IsService)
        {
            var file = Header(d.Location) +
                       $"using System.Data.Common;{Nl}using {ContractsNs};{Nl}using Neo.Core.Results;{Nl}using Neo.Data.Procedures;{Nl}{Nl}namespace {CoreNs};{Nl}{Nl}" +
                       contract + Nl + sb;
            return [File(CoreOutput, $"{d.Name}StoredProcedures", file)];
        }

        return
        [
            File(ApplicationOutput, $"I{d.Name}StoredProcedures",
                Header(d.Location) + Usings("System.Data.Common", ContractsNs, "Neo.Core.Results") + $"{Nl}namespace {AppNs};{Nl}{Nl}" + contract),
            File(InfrastructureOutput, $"{d.Name}StoredProcedures",
                Header(d.Location) + Usings("System.Data.Common", ContractsNs, AppNs, "Neo.Core.Results", "Neo.Data.Procedures") + $"{Nl}namespace {InfraNs};{Nl}{Nl}" + sb),
        ];
    }

    private static string Mapper(BoundProc p)
        => p.Def.Result is { Entity: { } entity } ? $"{entity}Repository.Map" : $"Map{p.ResultRecord}";

    // ───────────────────────── web ─────────────────────────

    private string ProcedureApiFile(DomainDef d, IReadOnlyList<BoundProc> procs)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using Microsoft.AspNetCore.Builder;{Nl}using Microsoft.AspNetCore.Http;{Nl}using Microsoft.AspNetCore.Routing;{Nl}");
        sb.Append($"using {ContractsNs};{Nl}{AppUsing}using Neo.Web.Errors;{Nl}{Nl}namespace {WebNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} 도메인의 손으로 쓴 SP 엔드포인트. WithName = OpenAPI operationId (orval 훅 이름).</summary>{Nl}");
        sb.Append($"public static class {d.Name}ProcedureApi{Nl}{{{Nl}");
        sb.Append($"    /// <summary>엔드포인트를 등록하고 그룹({d.Name}Routes.Prefix)을 돌려준다.</summary>{Nl}");
        sb.Append($"    public static RouteGroupBuilder Map{d.Name}ProcedureApi(this IEndpointRouteBuilder app){Nl}    {{{Nl}");
        sb.Append($"        var group = app.MapGroup({d.Name}Routes.Prefix).WithTags(\"{d.Name}\");{Nl}");

        foreach (var p in procs)
        {
            var bound = p.Def.Binds.Where(b => b.From != BindSource.Body).Select(b => p.Inputs.Single(i => i.Sp.Name == b.Param)).ToList();
            var lambda = bound.Select(i => $"{ParamType(i.Sp, !i.Required)} {i.Arg}").ToList();
            List<string> args;
            if (p.Request is { } request)
            {
                lambda.Add($"{request} request");
                args = [.. bound.Select(i => i.Arg), "request", "ct"];
            }
            else
            {
                args = [.. bound.Select(i => $"{i.Arg.TrimStart('@')}: {i.Arg}"), "cancellationToken: ct"];
            }
            lambda.AddRange([$"I{d.Name}StoredProcedures procedures", "HttpContext http", "CancellationToken ct"]);

            var method = p.Def.ApiMethod switch { "GET" => "MapGet", "POST" => "MapPost", "PUT" => "MapPut", "PATCH" => "MapPatch", _ => "MapDelete" };
            var produces = p.ResultType is { } t ? $".Produces<{t}>()" : ".Produces(StatusCodes.Status204NoContent)";
            sb.Append($"{Nl}        group.{method}(\"{p.Def.ApiPath}\", async ({string.Join(", ", lambda)}){Nl}");
            sb.Append($"            => NeoResults.From(await procedures.{p.Op}Async({string.Join(", ", args)}), http)){Nl}");
            sb.Append($"            .WithName(\"{p.Op}\"){Access(p.Def.Access)}{Nl}");
            if (p.Def.Description is { } description) sb.Append($"            .WithSummary({String(description)}){Nl}");
            sb.Append($"            {produces}.ProducesValidationProblem(){ProcProblems(d, p)}{Problems(p.Def.Access)};{Nl}");
        }

        sb.Append($"{Nl}        return group;{Nl}    }}{Nl}}}{Nl}");
        return sb.ToString();
    }

    /// <summary>Returns 의 코드 → 문제 응답 상태 (2 = 400 은 항상).</summary>
    private static string ProcProblems(DomainDef d, BoundProc p)
    {
        var statuses = new SortedSet<int>();
        foreach (var code in p.Def.Returns)
        {
            var kind = code == 3 ? ErrorKind.NotFound : code == ModelValidator.VersionMismatchCode ? ErrorKind.PreconditionFailed : d.Errors.FirstOrDefault(e => e.Code == code)?.Kind;
            switch (kind)
            {
                case ErrorKind.NotFound: statuses.Add(404); break;
                case ErrorKind.Conflict: statuses.Add(409); break;
                case ErrorKind.Unauthorized: statuses.Add(401); break;
                case ErrorKind.Forbidden: statuses.Add(403); break;
                case ErrorKind.PreconditionFailed: statuses.Add(412); break;
                case ErrorKind.Failure: statuses.Add(500); break;
            }
        }
        return string.Concat(statuses.Select(s => $".ProducesProblem(StatusCodes.Status{s}{StatusName(s)})"));
    }

    private static string StatusName(int status) => status switch
    {
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "NotFound",
        409 => "Conflict",
        412 => "PreconditionFailed",
        _ => "InternalServerError",
    };
}
