using System.Text;
using Neo.CodeGen.Model;
using static Neo.CodeGen.Emit.CSharp.CSharpSyntax;

namespace Neo.CodeGen.Emit.CSharp;

/// <summary>
/// client 출력 (docs/ENTITY_CODEGEN.md §11.6): 엔티티 API 마다 Neo.Client 기반 &lt;엔티티&gt;ApiClient,
/// 도메인마다 System.Text.Json 소스 생성 컨텍스트(&lt;도메인&gt;ClientJsonContext — 리플렉션 없음, IL2CPP 안전)와 NeoClient 확장 메서드.
/// Contracts(Dto · 요청 · 경로)를 그대로 쓴다 — Contracts 가 netstandard2.1 도 대상으로 해야 Unity 에서 받는다.
/// </summary>
public sealed partial class CSharpEmitter
{
    public const string ClientOutput = "client";

    private string ClientNs => $"{rootNamespace}.Client";

    private static string ClientClass(EntityDef e) => $"{e.Name}ApiClient";

    private static string JsonContext(DomainDef d) => $"{d.Name}ClientJsonContext";

    /// <summary>client 출력 파일 (Generator 가 neo-codegen.json 에 client 가 있을 때만 부른다).</summary>
    public IEnumerable<GeneratedFile> EmitClient()
    {
        foreach (var domain in model.Domains)
        {
            var entities = domain.Entities.Where(HasCrud).Where(HasApi).ToList();
            if (entities.Count == 0 && domain.Actions.Count == 0) continue;

            foreach (var entity in entities)
                yield return File(ClientOutput, ClientClass(entity), ClientFile(domain, entity));
            if (domain.Actions.Count > 0)
                yield return File(ClientOutput, ActionsClient(domain), ActionsClientFile(domain));
            yield return File(ClientOutput, JsonContext(domain), ClientJsonContextFile(domain, entities));
            yield return File(ClientOutput, $"{domain.Name}NeoClientExtensions", ClientExtensionsFile(domain, entities));
        }
    }

    /// <summary>netstandard2.1 에 없는 타입을 쓰는 API 필드 (DateOnly) — Contracts 를 Unity 대상으로 만들 수 없다.</summary>
    public IEnumerable<(EntityDef Entity, FieldDef Field)> NetStandardIncompatibleFields()
        => model.Domains.SelectMany(d => d.Entities).Where(HasCrud).Where(HasApi)
            .SelectMany(e => CrudShape.ReadFields(e).Concat(CrudShape.WriteFields(e)).Distinct()
                .Where(f => CrudShape.Resolve(f.Type, model).Kind == TypeKind.Date)
                .Select(f => (e, f)));

    private static bool ClientCanWrite(EntityDef e, CrudOp op) => ApiWrites(e) && CrudShape.Ops(e).Contains(op);

    private static bool HasRequest(EntityDef e) => CrudShape.WriteFields(e).Any() && HasWrite(e);

    /// <summary>클라이언트 거르기 매개변수 (모두 선택 — null 이면 보내지 않는다). 여러 값은 IEnumerable.</summary>
    private string ClientFilterParams(EntityDef e) => string.Concat(CrudShape.FilterParams(e).Select(p => p.Kind == FilterParamKind.In
        ? $"IEnumerable<{Type(p.Field.Type, model)}>? {FilterArg(p)} = null, "
        : $"{FilterType(p)} {FilterArg(p)} = null, "));

    private static string ClientFilterQuery(EntityDef e) => string.Concat(CrudShape.FilterParams(e).Select(p =>
        $".{(p.Kind == FilterParamKind.In ? "AddEach" : "Add")}(\"{FilterArg(p).TrimStart('@')}\", {FilterArg(p)})"));

    private static string ClientFilterDocs(EntityDef e)
    {
        var sb = new StringBuilder();
        foreach (var p in CrudShape.FilterParams(e))
        {
            var what = p.Kind switch
            {
                FilterParamKind.In => "이 값들 중 하나",
                FilterParamKind.From => "이 값 이상",
                FilterParamKind.To => "이 값 이하",
                FilterParamKind.IsNull => "true 면 값이 없는 행, false 면 있는 행",
                _ => "이 값과 같은 행",
            };
            sb.Append($"    /// <param name=\"{FilterArg(p).TrimStart('@')}\">{Doc(p.Field.Name)}: {what} (null 이면 거르지 않는다)</param>{Nl}");
        }
        return sb.ToString();
    }

    private string ClientFile(DomainDef d, EntityDef e)
    {
        var ops = CrudShape.Ops(e).ToHashSet();
        var dto = Dto(e);
        var req = Request(e);
        var routes = $"{d.Name}Routes";
        var ctx = $"{JsonContext(d)}.Default";
        var hasSearch = CrudShape.SearchFields(e).Count > 0;
        var version = e.RowVersion is { } v && v.Api.HasFlag(ApiAccess.Read) ? v : null;
        var required = version is not null && e.Api!.IfMatchRequired;
        var keyParams = KeyParams(e);
        var keyArgs = KeyArgs(e);

        var sb = new StringBuilder(Header(e.Location));
        sb.Append($"using Neo.Client;{Nl}using {ContractsNs};{Nl}{Nl}namespace {ClientNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(e.Description ?? e.Name)} — <c>{Route(d, e)}</c> 호출 (Neo.Client: 토큰 자동 갱신 · ProblemDetails → ApiError). 손코드는 partial 로 더한다.</summary>{Nl}");
        sb.Append($"public sealed partial class {ClientClass(e)}{Nl}{{{Nl}");
        sb.Append($"    public {ClientClass(e)}(NeoClient client) => Client = client ?? throw new ArgumentNullException(nameof(client));{Nl}{Nl}");
        sb.Append($"    public NeoClient Client {{ get; }}{Nl}");

        if (ops.Contains(CrudOp.List))
        {
            sb.Append($"{Nl}    /// <summary>목록 (GET {Route(d, e)}) — 페이지 기본 1, 크기 기본 20.</summary>{Nl}");
            if (hasSearch) sb.Append($"    /// <param name=\"q\">검색어 ({string.Join(" · ", CrudShape.SearchFields(e).Select(f => Doc(f.Name)))})</param>{Nl}");
            sb.Append(ClientFilterDocs(e));
            sb.Append($"    public Task<ApiResult<ApiPage<{dto}>>> ListAsync({(hasSearch ? "string? q = null, " : "")}{ClientFilterParams(e)}int? page = null, int? size = null, CancellationToken cancellationToken = default){Nl}");
            sb.Append($"        => Client.GetAsync(new NeoQuery(){(hasSearch ? ".Add(\"q\", q)" : "")}{ClientFilterQuery(e)}.Add(\"page\", page).Add(\"size\", size).AppendTo({routes}.{Plural(e)}), {ctx}.{dto}Page, null, cancellationToken);{Nl}");
        }
        if (HasOptions(e))
        {
            sb.Append($"{Nl}    /// <summary>드롭다운 항목 (GET …/options — 키와 표시 필드만, 최대 {CrudShape.MaxOptions}건).</summary>{Nl}");
            sb.Append(ClientFilterDocs(e));
            sb.Append($"    public Task<ApiResult<IReadOnlyList<{Option(e)}>>> ListOptionsAsync({ClientFilterParams(e)}CancellationToken cancellationToken = default){Nl}");
            sb.Append($"        => Client.GetAsync(new NeoQuery(){ClientFilterQuery(e)}.AppendTo({routes}.{Plural(e)} + \"/options\"), {ctx}.{Option(e)}List, null, cancellationToken);{Nl}");
        }
        if (ops.Contains(CrudOp.Get))
        {
            sb.Append($"{Nl}    /// <summary>키로 하나{(version is null ? "" : $" — <see cref=\"ApiResult.Version\"/> 가 행 버전 (ETag)")}. 없으면 404 (not_found).</summary>{Nl}");
            sb.Append($"    public Task<ApiResult<{dto}>> GetAsync({keyParams}, CancellationToken cancellationToken = default){Nl}");
            sb.Append($"        => Client.GetAsync({routes}.{e.Name}({keyArgs}), {ctx}.{dto}, null, cancellationToken);{Nl}");
        }
        foreach (var u in CrudShape.Lookups(e))
        {
            var fields = u.Fields.Select(n => e.FindField(n)!).ToList();
            sb.Append($"{Nl}    /// <summary>유니크 키 ({string.Join(" · ", fields.Select(f => Doc(f.Name)))}) 로 하나. 없으면 404.</summary>{Nl}");
            sb.Append($"    public Task<ApiResult<{dto}>> Get{LookupSuffix(u)}Async({string.Join(", ", fields.Select(f => $"{Type(f.Type, model)} {Arg(f)}"))}, CancellationToken cancellationToken = default){Nl}");
            sb.Append($"        => Client.GetAsync({routes}.{e.Name}{LookupSuffix(u)}({string.Join(", ", fields.Select(Arg))}), {ctx}.{dto}, null, cancellationToken);{Nl}");
        }

        if (HasRequest(e))
        {
            var versionParam = version is null ? "" : "long? rowVersion = null, ";
            var options = version is null ? "null" : "IfMatch(rowVersion)";
            var versionDoc = version is null ? "" : required
                ? $"    /// <param name=\"rowVersion\">조회한 행 버전 (If-Match) — 이 엔티티는 필수 (없으면 428). 다르면 412 (<see cref=\"ApiError.IsVersionMismatch\"/>).</param>{Nl}"
                : $"    /// <param name=\"rowVersion\">조회한 행 버전 (If-Match). 다르면 412 (<see cref=\"ApiError.IsVersionMismatch\"/>), null 이면 검사하지 않는다.</param>{Nl}";
            if (ClientCanWrite(e, CrudOp.Insert))
            {
                sb.Append($"{Nl}    /// <summary>추가 (POST) → 201 + 만든 행. 검증 실패 400 (<see cref=\"ApiError.FieldErrors\"/>){(e.Uniques.Count > 0 ? ", 중복 409" : "")}.</summary>{Nl}");
                sb.Append($"    public Task<ApiResult<{dto}>> CreateAsync({req} request, CancellationToken cancellationToken = default){Nl}");
                sb.Append($"        => Client.SendAsync(HttpMethod.Post, {routes}.{Plural(e)}, request, {ctx}.{req}, {ctx}.{dto}, null, cancellationToken);{Nl}");
            }
            if (ClientCanWrite(e, CrudOp.Update))
            {
                sb.Append($"{Nl}    /// <summary>수정 (PUT) → 바뀐 행.</summary>{Nl}");
                sb.Append(versionDoc);
                sb.Append($"    public Task<ApiResult<{dto}>> UpdateAsync({keyParams}, {req} request, {versionParam}CancellationToken cancellationToken = default){Nl}");
                sb.Append($"        => Client.SendAsync(HttpMethod.Put, {routes}.{e.Name}({keyArgs}), request, {ctx}.{req}, {ctx}.{dto}, {options}, cancellationToken);{Nl}");
            }
        }
        if (ClientCanWrite(e, CrudOp.Delete))
        {
            var versionParam = version is null ? "" : "long? rowVersion = null, ";
            sb.Append($"{Nl}    /// <summary>삭제 (DELETE) → 204.</summary>{Nl}");
            if (version is not null) sb.Append($"    /// <param name=\"rowVersion\">조회한 행 버전 (If-Match). 다르면 412{(required ? ", 이 엔티티는 필수 (없으면 428)" : ", null 이면 검사하지 않는다")}.</param>{Nl}");
            sb.Append($"    public Task<ApiResult> DeleteAsync({keyParams}, {versionParam}CancellationToken cancellationToken = default){Nl}");
            sb.Append($"        => Client.DeleteAsync({routes}.{e.Name}({keyArgs}), {(version is null ? "null" : "IfMatch(rowVersion)")}, cancellationToken);{Nl}");
        }
        if (version is not null && (ClientCanWrite(e, CrudOp.Update) || ClientCanWrite(e, CrudOp.Delete)))
            sb.Append($"{Nl}    private static RequestOptions? IfMatch(long? rowVersion) => rowVersion is {{ }} version ? RequestOptions.WithIfMatch(version) : null;{Nl}");

        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private string ClientJsonContextFile(DomainDef d, IReadOnlyList<EntityDef> entities)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using System.Text.Json;{Nl}using System.Text.Json.Serialization;{Nl}using Neo.Client;{Nl}using {ContractsNs};{Nl}{Nl}namespace {ClientNs};{Nl}{Nl}");
        sb.Append($"/// <summary>{Doc(d.Name)} API DTO 의 System.Text.Json 소스 생성 컨텍스트 (서버와 같은 Web 기본값). 생성 ApiClient 가 쓰고, 리플렉션이 없어 IL2CPP · NativeAOT 에서도 안전하다.</summary>{Nl}");
        sb.Append($"[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]{Nl}");
        foreach (var e in entities)
        {
            sb.Append($"[JsonSerializable(typeof({Dto(e)}))]{Nl}");
            if (CrudShape.Ops(e).Contains(CrudOp.List)) sb.Append($"[JsonSerializable(typeof(ApiPage<{Dto(e)}>), TypeInfoPropertyName = \"{Dto(e)}Page\")]{Nl}");
            if (HasOptions(e)) sb.Append($"[JsonSerializable(typeof(IReadOnlyList<{Option(e)}>), TypeInfoPropertyName = \"{Option(e)}List\")]{Nl}");
            if (HasRequest(e) && (ClientCanWrite(e, CrudOp.Insert) || ClientCanWrite(e, CrudOp.Update))) sb.Append($"[JsonSerializable(typeof({Request(e)}))]{Nl}");
        }
        foreach (var line in ActionJsonSerializable(d)) sb.Append(line).Append(Nl);
        sb.Append($"public sealed partial class {JsonContext(d)} : JsonSerializerContext{Nl}{{{Nl}}}{Nl}");
        return sb.ToString();
    }

    private string ClientExtensionsFile(DomainDef d, IReadOnlyList<EntityDef> entities)
    {
        var sb = new StringBuilder(Header(d.Location));
        sb.Append($"using Neo.Client;{Nl}{Nl}namespace {ClientNs};{Nl}{Nl}");
        var example = entities.Count > 0 ? $"neo.{Plural(entities[0])}().ListAsync()" : $"neo.{d.Name}Actions().{d.Actions[0].Name}Async(…)";
        sb.Append($"/// <summary>NeoClient 에서 {Doc(d.Name)} API 클라이언트를 얻는다: <c>{example}</c>. 클라이언트는 가벼워 매번 만들어도 된다.</summary>{Nl}");
        sb.Append($"public static class {d.Name}NeoClientExtensions{Nl}{{{Nl}");
        var members = entities.Select(e => $"    public static {ClientClass(e)} {Plural(e)}(this NeoClient client) => new(client);{Nl}").ToList();
        if (d.Actions.Count > 0) members.Add($"    public static {ActionsClient(d)} {d.Name}Actions(this NeoClient client) => new(client);{Nl}");
        sb.Append(string.Join(Nl, members));
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }
}
