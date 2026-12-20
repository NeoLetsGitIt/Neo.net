using System.Globalization;
using System.Text;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;
using static Neo.CodeGen.Emit.CSharp.CSharpSyntax;

namespace Neo.CodeGen.Emit.CSharp;

/// <summary>
/// 액션 (docs/ENTITY_CODEGEN.md §3.6): 모델이 정한 업무 API 의 모양 → 생성 코드, 동작은 손코드.
/// <list type="bullet">
/// <item>contracts — 입력 클래스(DataAnnotations 검증) · 출력 레코드 · &lt;도메인&gt;ActionRoutes</item>
/// <item>core / application — I&lt;도메인&gt;Actions (손코드가 구현해 DI 에 등록)</item>
/// <item>web — Map&lt;도메인&gt;Actions: 검증 → 인터페이스 호출 → Result → HTTP (인증 · 멱등 키 · 요청 제한 · OpenAPI)</item>
/// <item>client — &lt;도메인&gt;ActionsClient (Neo.Client, 소스 생성 JSON), tsClient — &lt;도메인&gt;Actions (@neo/game-client)</item>
/// </list>
/// </summary>
public sealed partial class CSharpEmitter
{
    private static string ActionRoutes(DomainDef d) => $"{d.Name}ActionRoutes";
    private static string ActionsInterface(DomainDef d) => $"I{d.Name}Actions";
    private static string ActionsClient(DomainDef d) => $"{d.Name}ActionsClient";
    private static string ActionProp(ActionFieldDef f) => Naming.ToPascal(f.Name);

    /// <summary>출력 형식 (목록이면 IReadOnlyList). 출력이 없으면 null.</summary>
    private static string? ActionResult(ActionDef a) => a.Output is null ? null : a.Output.Many ? $"IReadOnlyList<{a.Output.Name}>" : a.Output.Name;

    private string ActionFieldType(ActionFieldDef f) => Type(f.Type, model) + (f.Nullable ? "?" : "");

    /// <summary>엔티티 · SP 없이 액션만 있는 도메인 — 저장소 · 연결 · 등록 파일을 만들지 않는다 (DB 를 쓰지 않는 서버도 받게).</summary>
    private static bool ActionsOnly(DomainDef d) => d.Entities.Count == 0 && d.Procs.Count == 0 && d.Actions.Count > 0;

    // ───────────────────────── contracts ─────────────────────────

    private IEnumerable<GeneratedFile> ActionContractFiles(DomainDef d)
    {
        if (d.Actions.Count == 0) yield break;
        foreach (var a in d.Actions)
        {
            if (a.Input is { } input) yield return File(ContractsOutput, input.Name, ActionInputFile(a, input));
            if (a.Output is { } output) yield return File(ContractsOutput, output.Name, ActionOutputFile(a, output));
        }
        yield return File(ContractsOutput, ActionRoutes(d), ActionRoutesFile(d));
    }

    private string ActionInputFile(ActionDef a, ActionShapeDef input)
    {
        var sb = new StringBuilder(Header(input.Location));
        sb.Append($"using System.ComponentModel.DataAnnotations;{Nl}{Nl}namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(a.Name)} 요청 ({a.Method} — {(a.InputFromQuery ? "쿼리 문자열" : "본문")}). 검증 규칙은 서버가 같은 특성으로 확인한다 (어기면 400).</summary>{Nl}");
        sb.Append($"public sealed class {input.Name}{Nl}{{{Nl}");
        foreach (var f in input.Fields)
        {
            sb.Append(Summary(f.Description, "    "));
            var resolved = CrudShape.Resolve(f.Type, model);
            if (!f.Nullable && IsReference(resolved)) sb.Append(f.NotBlank ? $"    [Required]{Nl}" : $"    [Required(AllowEmptyStrings = true)]{Nl}");
            if (f.MinLength is { } minLength) sb.Append($"    [MinLength({minLength})]{Nl}");
            if (resolved.Kind is TypeKind.String && resolved.Length is > 0 and var length) sb.Append($"    [StringLength({length})]{Nl}");
            if (resolved.Kind is TypeKind.SysName) sb.Append($"    [StringLength({LogicalType.SysNameLength})]{Nl}");
            if (f.Min is not null || f.Max is not null) sb.Append($"    {RangeAttribute(f)}{Nl}");
            if (f.Type.Kind == TypeKind.Enum) sb.Append($"    [EnumDataType(typeof({CrudShape.FindEnum(f.Type, model).Name}))]{Nl}");
            var initializer = !f.Nullable && resolved.Kind is TypeKind.String or TypeKind.SysName or TypeKind.Json ? " = string.Empty;"
                : !f.Nullable && resolved.Kind is TypeKind.Binary ? " = [];" : "";
            sb.Append($"    public {ActionFieldType(f)} {ActionProp(f)} {{ get; set; }}{initializer}{Nl}{Nl}");
        }
        sb.Length -= Nl.Length;
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    /// <summary>[Range] — 정수는 int / long, 실수 · decimal 은 double (한쪽만 정하면 다른 쪽은 그 형식의 끝 값).</summary>
    private static string RangeAttribute(ActionFieldDef f)
    {
        static string Num(decimal value) => value.ToString(CultureInfo.InvariantCulture);
        if (f.Type.IsInteger)
        {
            var (lo, hi) = f.Type.IntegerRange!.Value;
            var min = f.Min is { } a ? (long)decimal.Ceiling(a) : lo;
            var max = f.Max is { } b ? (long)decimal.Floor(b) : hi;
            return min >= int.MinValue && max <= int.MaxValue
                ? $"[Range({min.ToString(CultureInfo.InvariantCulture)}, {max.ToString(CultureInfo.InvariantCulture)})]"
                : $"[Range(typeof(long), \"{min.ToString(CultureInfo.InvariantCulture)}\", \"{max.ToString(CultureInfo.InvariantCulture)}\", ParseLimitsInInvariantCulture = true)]";
        }
        var from = f.Min is { } x ? Num(x) : "double.MinValue";
        var to = f.Max is { } y ? Num(y) : "double.MaxValue";
        return $"[Range({(from.Contains('.') || from.StartsWith('d') ? from : from + ".0")}, {(to.Contains('.') || to.StartsWith('d') ? to : to + ".0")})]";
    }

    private string ActionOutputFile(ActionDef a, ActionShapeDef output)
    {
        var sb = new StringBuilder(Header(output.Location));
        sb.Append($"namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(a.Name)} 응답{(output.Many ? " (목록의 한 항목)" : "")}.</summary>{Nl}");
        foreach (var f in output.Fields.Where(f => f.Description is not null))
            sb.Append($"/// <param name=\"{ActionProp(f)}\">{Doc(f.Description!)}</param>{Nl}");
        sb.Append($"public sealed record {output.Name}({Nl}");
        sb.Append(string.Join($",{Nl}", output.Fields.Select(f => $"    {ActionFieldType(f)} {ActionProp(f)}")));
        sb.Append($");{Nl}");
        return sb.ToString();
    }

    private string ActionRoutesFile(DomainDef d)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"namespace {ContractsNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} 액션 경로 (서버 엔드포인트 · 클라이언트 호출 공용).</summary>{Nl}");
        sb.Append($"public static class {ActionRoutes(d)}{Nl}{{{Nl}");
        sb.Append($"    public const string Prefix = \"{RoutePrefix(d)}\";{Nl}");
        foreach (var a in d.Actions)
        {
            sb.Append($"{Nl}    /// <summary>{a.Method}{(a.Description is { } description ? " — " + Doc(description) : "")}</summary>{Nl}");
            sb.Append($"    public const string {a.Name} = Prefix + \"/{a.Path}\";{Nl}");
        }
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    // ───────────────────────── core / application ─────────────────────────

    private string ActionInterfaceFile(DomainDef d)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using {ContractsNs};{Nl}using Neo.Core.Results;{Nl}{Nl}namespace {AppNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Nl}/// {Doc(d.Name)} 액션 — 모델이 정한 업무 API. 손코드가 구현해 DI 에 등록한다 (<c>services.AddScoped&lt;{ActionsInterface(d)}, …&gt;()</c>).{Nl}");
        sb.Append($"/// 입력은 엔드포인트가 이미 검증했다 (DataAnnotations). 실패는 <see cref=\"Error\"/> 로 돌려주면 ProblemDetails 가 된다 (Validation 400 · NotFound 404 · Conflict 409 …).{Nl}");
        sb.Append($"/// 현재 사용자는 <c>Neo.Core.Abstractions.ICurrentUser</c> 를 주입받는다.{Nl}/// </summary>{Nl}");
        sb.Append($"public interface {ActionsInterface(d)}{Nl}{{");
        foreach (var a in d.Actions)
        {
            sb.Append($"{Nl}    /// <summary>{(a.Description is { } description ? Doc(description) + " " : "")}({a.Method} {RoutePrefix(d)}/{a.Path})</summary>{Nl}");
            if (a.Idempotency != IdempotencyMode.None)
                sb.Append($"    /// <param name=\"idempotencyKey\">요청의 Idempotency-Key{(a.Idempotency == IdempotencyMode.Optional ? " (없으면 null)" : "")} — 같은 키의 재요청은 미들웨어가 처음 응답으로 돌려주므로, 원장 참조 ID 처럼 업무 쪽 중복 방지 키로 쓴다.</param>{Nl}");
            sb.Append($"    Task<{(ActionResult(a) is { } result ? $"Result<{result}>" : "Result")}> {a.Name}Async({ActionParams(a)}CancellationToken cancellationToken);{Nl}");
        }
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private static string ActionParams(ActionDef a)
        => (a.Input is { } input ? $"{input.Name} request, " : "")
           + a.Idempotency switch { IdempotencyMode.Required => "string idempotencyKey, ", IdempotencyMode.Optional => "string? idempotencyKey, ", _ => "" };

    // ───────────────────────── web ─────────────────────────

    private string ActionApiFile(DomainDef d)
    {
        var idempotent = d.Actions.Any(a => a.Idempotency != IdempotencyMode.None);
        var validated = d.Actions.Any(a => a.Input is not null);
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using Microsoft.AspNetCore.Builder;{Nl}using Microsoft.AspNetCore.Http;{Nl}using Microsoft.AspNetCore.Routing;{Nl}");
        sb.Append($"using {ContractsNs};{Nl}{AppUsing}");
        if (validated) sb.Append($"using Neo.Core.Results;{Nl}");
        sb.Append($"using Neo.Web.Errors;{Nl}");
        if (idempotent) sb.Append($"using Neo.Web.Idempotency;{Nl}");
        sb.Append($"{Nl}namespace {WebNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} 액션 엔드포인트 — 입력 검증 → <see cref=\"{ActionsInterface(d)}\"/> → Result → HTTP. WithName = OpenAPI operationId.</summary>{Nl}");
        sb.Append($"public static class {d.Name}ActionApi{Nl}{{{Nl}");
        sb.Append($"    /// <summary>엔드포인트를 등록하고 그룹({ActionRoutes(d)}.Prefix)을 돌려준다. 구현({ActionsInterface(d)})은 DI 에 따로 등록한다.</summary>{Nl}");
        sb.Append($"    public static RouteGroupBuilder Map{d.Name}Actions(this IEndpointRouteBuilder app){Nl}    {{{Nl}");
        sb.Append($"        var group = app.MapGroup({ActionRoutes(d)}.Prefix).WithTags(\"{d.Name}\");{Nl}");

        foreach (var a in d.Actions)
        {
            var lambda = new List<string>();
            var args = new List<string>();
            if (a.Input is { } input)
            {
                lambda.Add(a.InputFromQuery ? $"[AsParameters] {input.Name} request" : $"{input.Name} request");
                args.Add("request");
            }
            lambda.AddRange([$"{ActionsInterface(d)} actions", "HttpContext http", "CancellationToken ct"]);
            if (a.Idempotency == IdempotencyMode.Required) args.Add("http.GetIdempotencyKey()!");
            else if (a.Idempotency == IdempotencyMode.Optional) args.Add("http.GetIdempotencyKey()");
            args.Add("ct");

            var method = a.Method switch { "GET" => "MapGet", "POST" => "MapPost", "PUT" => "MapPut", "PATCH" => "MapPatch", _ => "MapDelete" };
            var call = $"NeoResults.From(await actions.{a.Name}Async({string.Join(", ", args)}), http)";
            sb.Append($"{Nl}        group.{method}(\"{a.Path}\", async ({string.Join(", ", lambda)}){Nl}");
            sb.Append(a.Input is null
                ? $"            => {call}){Nl}"
                : $"            => new ValidationErrors().AddDataAnnotations(request).ToError() is {{ }} invalid{Nl}                ? NeoResults.Problem(invalid, http){Nl}                : {call}){Nl}");
            sb.Append($"            .WithName(\"{a.Name}\"){Access(a.Access)}");
            if (a.Idempotency != IdempotencyMode.None) sb.Append($".RequireIdempotency({(a.Idempotency == IdempotencyMode.Required ? "required: true" : "")})");
            if (a.RateLimit is { } policy) sb.Append($".RequireRateLimiting(\"{policy}\")");
            sb.Append(Nl);
            if (a.Description is { } description) sb.Append($"            .WithSummary({String(description)}){Nl}");
            var produces = ActionResult(a) is { } t ? $".Produces<{t}>()" : ".Produces(StatusCodes.Status204NoContent)";
            sb.Append($"            {produces}{(a.Input is null ? "" : ".ProducesValidationProblem()")}{ActionProblems(d, a)}{Problems(a.Access)};{Nl}");
        }

        sb.Append($"{Nl}        return group;{Nl}    }}{Nl}}}{Nl}");
        return sb.ToString();
    }

    /// <summary>Returns 의 코드 → 문제 응답 상태 (Validation 은 입력이 있으면 이미 400).</summary>
    private static string ActionProblems(DomainDef d, ActionDef a)
    {
        var statuses = new SortedSet<int>();
        foreach (var code in a.Returns)
        {
            var kind = ModelValidator.CommonErrorCodes.TryGetValue(code, out var common) && code > 2 ? common : d.Errors.FirstOrDefault(e => e.Code == code)?.Kind;
            switch (kind)
            {
                case ErrorKind.NotFound: statuses.Add(404); break;
                case ErrorKind.Conflict: statuses.Add(409); break;
                case ErrorKind.Forbidden: statuses.Add(403); break;
                case ErrorKind.PreconditionFailed: statuses.Add(412); break;
                case ErrorKind.Failure: statuses.Add(500); break;
            }
        }
        if (a.Input is null && a.Returns.Any(c => c == 2 || d.Errors.Any(e => e.Code == c && e.Kind == ErrorKind.Validation))) statuses.Add(400);
        return string.Concat(statuses.Select(s => s == 400 ? ".ProducesValidationProblem()" : $".ProducesProblem(StatusCodes.Status{s}{StatusName(s)})"));
    }

    // ───────────────────────── client (C#) ─────────────────────────

    private string ActionsClientFile(DomainDef d)
    {
        var ctx = $"{JsonContext(d)}.Default";
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using Neo.Client;{Nl}using {ContractsNs};{Nl}{Nl}namespace {ClientNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} 액션 호출 (Neo.Client: 토큰 자동 갱신 · ProblemDetails → ApiError · 소스 생성 JSON). 손코드는 partial 로 더한다.</summary>{Nl}");
        sb.Append($"public sealed partial class {ActionsClient(d)}{Nl}{{{Nl}");
        sb.Append($"    public {ActionsClient(d)}(NeoClient client) => Client = client ?? throw new ArgumentNullException(nameof(client));{Nl}{Nl}");
        sb.Append($"    public NeoClient Client {{ get; }}{Nl}");

        foreach (var a in d.Actions)
        {
            var result = ActionResult(a);
            var resultInfo = a.Output is null ? null : a.Output.Many ? $"{ctx}.{a.Output.Name}List" : $"{ctx}.{a.Output.Name}";
            var route = $"{ActionRoutes(d)}.{a.Name}";
            var parameters = new List<string>();
            if (a.Input is { } input) parameters.Add($"{input.Name} request");
            if (a.Idempotency == IdempotencyMode.Required) parameters.Add("string idempotencyKey");
            else if (a.Idempotency == IdempotencyMode.Optional) parameters.Add("string? idempotencyKey = null");
            parameters.Add("CancellationToken cancellationToken = default");
            var options = a.Idempotency switch
            {
                IdempotencyMode.Required => "new RequestOptions { IdempotencyKey = idempotencyKey ?? throw new ArgumentNullException(nameof(idempotencyKey)) }",
                IdempotencyMode.Optional => "idempotencyKey is null ? null : new RequestOptions { IdempotencyKey = idempotencyKey }",
                _ => "null",
            };
            var verb = a.Method switch { "GET" => "Get", "POST" => "Post", "PUT" => "Put", "PATCH" => "Patch", _ => "Delete" };
            var path = a.Input is { } q && a.InputFromQuery
                ? $"new NeoQuery(){string.Concat(q.Fields.Select(f => $".Add(\"{Camel(ActionProp(f))}\", request.{ActionProp(f)})"))}.AppendTo({route})"
                : route;

            sb.Append($"{Nl}    /// <summary>{(a.Description is { } description ? Doc(description) + " " : "")}({a.Method} {RoutePrefix(d)}/{a.Path}){(a.Input is null ? "" : " — 검증 실패 400 (<see cref=\"ApiError.FieldErrors\"/>)")}.</summary>{Nl}");
            if (a.Idempotency != IdempotencyMode.None)
                sb.Append($"    /// <param name=\"idempotencyKey\">Idempotency-Key{(a.Idempotency == IdempotencyMode.Required ? " (필수)" : "")} — <see cref=\"RequestOptions.NewIdempotencyKey\"/> 로 만들고, 같은 요청을 다시 보낼 때(재시도)는 같은 키를 쓴다.</param>{Nl}");
            sb.Append($"    public Task<{(result is null ? "ApiResult" : $"ApiResult<{result}>")}> {a.Name}Async({string.Join(", ", parameters)}){Nl}");

            string body;
            if (a.Input is { } i && !a.InputFromQuery)
                body = result is null
                    ? $"Client.SendAsync(HttpMethod.{verb}, {path}, request, {ctx}.{i.Name}, {options}, cancellationToken)"
                    : $"Client.SendAsync(HttpMethod.{verb}, {path}, request, {ctx}.{i.Name}, {resultInfo}, {options}, cancellationToken)";
            else if (a.Method == "GET" && result is not null)
                body = $"Client.GetAsync({path}, {resultInfo}, {options}, cancellationToken)";
            else
                body = result is null
                    ? $"Client.SendAsync(HttpMethod.{verb}, {path}, null, null, {options}, cancellationToken)"
                    : $"Client.SendAsync(HttpMethod.{verb}, {path}, null, null, {options}, cancellationToken, {resultInfo})";
            sb.Append($"        => {body};{Nl}");
        }
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    /// <summary>소스 생성 컨텍스트에 넣을 액션 형식 (입력 · 출력 · 목록 출력).</summary>
    private static IEnumerable<string> ActionJsonSerializable(DomainDef d)
    {
        foreach (var a in d.Actions)
        {
            if (a.Input is { } input && !a.InputFromQuery) yield return $"[JsonSerializable(typeof({input.Name}))]";
            if (a.Output is { } output)
            {
                yield return output.Many
                    ? $"[JsonSerializable(typeof(IReadOnlyList<{output.Name}>), TypeInfoPropertyName = \"{output.Name}List\")]"
                    : $"[JsonSerializable(typeof({output.Name}))]";
            }
        }
    }

    // ───────────────────────── tsClient ─────────────────────────

    private string TsActionFieldType(ActionFieldDef f) => f.Nullable ? $"{TsType(f.Type)} | null" : TsType(f.Type);

    private static string TsActionProp(ActionFieldDef f) => Camel(Naming.ToPascal(f.Name));

    private string TsActionTypes(DomainDef d)
    {
        var sb = new StringBuilder();
        foreach (var a in d.Actions)
        {
            if (a.Input is { } input)
            {
                sb.Append($"{Nl}/** {TsDoc(a.Name)} 요청 ({a.Method} — {(a.InputFromQuery ? "쿼리 문자열" : "본문")}). 값이 없어도 되는 필드는 빼도 된다. */{Nl}export interface {input.Name} {{{Nl}");
                foreach (var f in input.Fields)
                {
                    var rules = TsRules(f);
                    if (f.Description is not null || rules.Length > 0) sb.Append($"  /** {TsDoc(string.Join(" ", new[] { f.Description, rules }.Where(x => !string.IsNullOrEmpty(x))))} */{Nl}");
                    sb.Append($"  {TsActionProp(f)}{(f.Nullable ? "?" : "")}: {TsActionFieldType(f)};{Nl}");
                }
                sb.Append($"}}{Nl}");
            }
            if (a.Output is { } output)
            {
                sb.Append($"{Nl}/** {TsDoc(a.Name)} 응답{(output.Many ? " (목록의 한 항목)" : "")}. */{Nl}export interface {output.Name} {{{Nl}");
                foreach (var f in output.Fields)
                {
                    if (f.Description is { } fd) sb.Append($"  /** {TsDoc(fd)} */{Nl}");
                    sb.Append($"  {TsActionProp(f)}: {TsActionFieldType(f)};{Nl}");
                }
                sb.Append($"}}{Nl}");
            }
        }
        return sb.ToString();
    }

    /// <summary>서버 검증 규칙을 주석으로 (TS 는 검사하지 않는다 — 서버가 400).</summary>
    private string TsRules(ActionFieldDef f)
    {
        var rules = new List<string>();
        var resolved = CrudShape.Resolve(f.Type, model);
        if (f.NotBlank) rules.Add("비어 있으면 안 됨");
        if (f.MinLength is { } min) rules.Add($"최소 {min}자");
        if (resolved.Kind is TypeKind.String && resolved.Length is > 0 and var length) rules.Add($"최대 {length}자");
        if (f.Min is { } lo) rules.Add($"{lo.ToString(CultureInfo.InvariantCulture)} 이상");
        if (f.Max is { } hi) rules.Add($"{hi.ToString(CultureInfo.InvariantCulture)} 이하");
        return rules.Count == 0 ? "" : $"({string.Join(", ", rules)})";
    }

    private string TsActionsClass(DomainDef d)
    {
        var sb = new StringBuilder();
        var routes = $"{Camel(d.Name)}ActionRoutes";
        sb.Append($"{Nl}/** {TsDoc(d.Name)} 액션 경로. */{Nl}export const {routes} = {{{Nl}");
        foreach (var a in d.Actions) sb.Append($"  {Camel(a.Name)}: \"{RoutePrefix(d)}/{a.Path}\",{Nl}");
        sb.Append($"}} as const;{Nl}");

        sb.Append($"{Nl}/**{Nl} * {TsDoc(d.Name)} 액션 호출 (@neo/game-client: 토큰 자동 갱신 · ProblemDetails → ApiError).{Nl} * 결과는 예외 대신 ApiResult — `if (r.isSuccess) r.value`.{Nl} */{Nl}");
        sb.Append($"export class {d.Name}Actions {{{Nl}  constructor(readonly client: NeoClient) {{}}{Nl}");
        foreach (var a in d.Actions)
        {
            var result = a.Output is null ? "void" : a.Output.Many ? $"{a.Output.Name}[]" : a.Output.Name;
            var parameters = new List<string>();
            if (a.Input is { } input) parameters.Add($"request: {input.Name}");
            if (a.Idempotency == IdempotencyMode.Required) parameters.Add("idempotencyKey: string");
            else if (a.Idempotency == IdempotencyMode.Optional) parameters.Add("idempotencyKey?: string | null");
            parameters.Add("options?: RequestOptions");
            var options = a.Idempotency == IdempotencyMode.None ? "options" : a.Idempotency == IdempotencyMode.Required
                ? "{ ...options, idempotencyKey }"
                : "idempotencyKey ? { ...options, idempotencyKey } : options";
            var route = $"{routes}.{Camel(a.Name)}";
            var keyDoc = a.Idempotency == IdempotencyMode.None ? "" : " idempotencyKey: NeoClient.newIdempotencyKey() 로 만들고, 다시 보낼 때는 같은 키.";

            sb.Append($"{Nl}  /** {(a.Description is { } description ? TsDoc(description) + " " : "")}({a.Method} {RoutePrefix(d)}/{a.Path}){(a.Input is null ? "" : " — 검증 실패 400 (error.field(\"…\"))")}.{keyDoc} */{Nl}");
            sb.Append($"  {Camel(a.Name)}({string.Join(", ", parameters)}): Promise<ApiResult<{result}>> {{{Nl}");
            if (a.Input is { } q && a.InputFromQuery)
            {
                sb.Append($"    const query = new NeoQuery(){string.Concat(q.Fields.Select(f => $"{Nl}      .add(\"{TsActionProp(f)}\", request.{TsActionProp(f)})"))};{Nl}");
                sb.Append(a.Method == "GET"
                    ? $"    return this.client.get<{result}>(query.appendTo({route}), {options});{Nl}"
                    : $"    return this.client.delete<{result}>(query.appendTo({route}), {options});{Nl}");
            }
            else
            {
                var verb = a.Method.ToLowerInvariant();
                var body = a.Input is null ? "undefined" : "request";
                sb.Append(verb is "get" or "delete"
                    ? $"    return this.client.{verb}<{result}>({route}, {options});{Nl}"
                    : $"    return this.client.{verb}<{result}>({route}, {body}, {options});{Nl}");
            }
            sb.Append($"  }}{Nl}");
        }
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }
}
