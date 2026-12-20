using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>
/// 액션 (§3.6): 모델의 업무 API 선언 → 입력 · 출력 · 경로 (contracts), I&lt;도메인&gt;Actions (application / core),
/// Map&lt;도메인&gt;Actions (web — 검증 · 인증 · 멱등 키 · 요청 제한), C# · TS 클라이언트.
/// </summary>
public sealed class ActionTests
{
    private const string Config = """
        { "layout": "service", "data": "ef", "namespace": "Neo.Test", "root": ".",
          "outputs": {
            "contracts": "Contracts/Generated", "application": "Application/Generated",
            "infrastructure": "Infrastructure/Generated", "web": "Web/Generated",
            "client": "Client/Generated", "tsClient": "ts/generated" } }
        """;

    private const string PackageConfig = """
        { "layout": "package", "namespace": "Neo.Shop", "root": ".",
          "outputs": { "contracts": "Contracts/Generated", "core": "Server/Generated/Core", "web": "Server/Generated/Web",
                       "client": "Client/Generated", "tsClient": "ts/generated" } }
        """;

    internal const string Body = """
        <Error code="4" kind="Conflict" key="shop.not_enough_gold" />
        <Enum name="Rarity" type="uint8">
          <Value name="Common" value="0" />
          <Value name="Rare" value="1" />
        </Enum>
        <Action name="Purchase" api="POST purchases" idempotency="required" description="물건 사기">
          <Input name="PurchaseRequest">
            <Field name="item_code" type="string(32)" notBlank="true" />
            <Field name="count" type="int32" min="1" max="99" />
          </Input>
          <Output name="PurchaseResultDto">
            <Field name="gold" type="int64" description="남은 골드" />
            <Field name="owned" type="int64" />
          </Output>
          <Returns codes="3,4" />
        </Action>
        <Action name="SendClicks" api="POST clicks" rateLimit="clicks">
          <Input name="ClickBatchRequest">
            <Field name="batch_id" type="string(64)" notBlank="true" />
            <Field name="count" type="int32" min="1" max="50" />
          </Input>
          <Output name="ClickResultDto">
            <Field name="granted" type="int64" />
          </Output>
        </Action>
        <Action name="ListItems" api="GET items" access="public">
          <Input name="ItemQuery">
            <Field name="rarity" type="enum:Rarity" nullable="true" />
            <Field name="max_price" type="int64" nullable="true" min="0" />
          </Input>
          <Output name="ShopItemDto" many="true">
            <Field name="code" type="string(32)" />
            <Field name="price" type="int64" />
            <Field name="rarity" type="enum:Rarity" />
            <Field name="note" type="string(max)" nullable="true" />
          </Output>
        </Action>
        <Action name="ResetDaily" api="POST daily/reset" access="policy:Shop.Admin" idempotency="optional" />
        """;

    private static Dictionary<string, string> Generate(string config = Config, string body = Body)
    {
        using var m = new TestModel(config).Domain(body, name: "Shop", prefix: "SH");
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        var d = new DiagnosticBag();
        new Generator(result).Run(check: false, d);
        Assert.False(d.HasErrors, string.Join(Environment.NewLine, d.Items));
        return Directory.GetFiles(m.Directory, "*.g.*", SearchOption.AllDirectories)
            .ToDictionary(
                p => Path.GetRelativePath(m.Directory, p).Replace('\\', '/'),
                p => File.ReadAllText(p).Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Actions_only_domain_gets_contracts_interface_endpoints_and_clients_but_no_data_access()
    {
        var files = Generate();

        Assert.Equal(
            [
                "Application/Generated/IShopActions.g.cs",
                "Client/Generated/ShopActionsClient.g.cs",
                "Client/Generated/ShopClientJsonContext.g.cs",
                "Client/Generated/ShopNeoClientExtensions.g.cs",
                "Contracts/Generated/ClickBatchRequest.g.cs",
                "Contracts/Generated/ClickResultDto.g.cs",
                "Contracts/Generated/ItemQuery.g.cs",
                "Contracts/Generated/PurchaseRequest.g.cs",
                "Contracts/Generated/PurchaseResultDto.g.cs",
                "Contracts/Generated/Rarity.g.cs",
                "Contracts/Generated/ShopActionRoutes.g.cs",
                "Contracts/Generated/ShopItemDto.g.cs",
                "Web/Generated/ShopActionApi.g.cs",
                "ts/generated/ShopApi.g.ts",
            ],
            files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Input_carries_the_validation_rules_and_output_is_a_record()
    {
        var files = Generate();

        var request = files["Contracts/Generated/PurchaseRequest.g.cs"];
        Assert.Contains("public sealed class PurchaseRequest", request);
        Assert.Contains("    [Required]\n    [StringLength(32)]\n    public string ItemCode { get; set; } = string.Empty;", request);
        Assert.Contains("    [Range(1, 99)]\n    public int Count { get; set; }", request);

        var query = files["Contracts/Generated/ItemQuery.g.cs"];
        Assert.Contains("    [EnumDataType(typeof(Rarity))]\n    public Rarity? Rarity { get; set; }", query);
        Assert.Contains("    [Range(typeof(long), \"0\", \"9223372036854775807\", ParseLimitsInInvariantCulture = true)]\n    public long? MaxPrice { get; set; }", query);

        var output = files["Contracts/Generated/PurchaseResultDto.g.cs"];
        Assert.Contains("/// <param name=\"Gold\">남은 골드</param>", output);
        Assert.Contains("public sealed record PurchaseResultDto(\n    long Gold,\n    long Owned);", output);

        var routes = files["Contracts/Generated/ShopActionRoutes.g.cs"];
        Assert.Contains("public const string Prefix = \"api/shop\";", routes);
        Assert.Contains("public const string Purchase = Prefix + \"/purchases\";", routes);
        Assert.Contains("public const string ResetDaily = Prefix + \"/daily/reset\";", routes);
    }

    [Fact]
    public void Interface_takes_the_input_and_the_idempotency_key_and_returns_a_result()
    {
        var code = Generate()["Application/Generated/IShopActions.g.cs"];

        Assert.Contains("namespace Neo.Test.Application;", code);
        Assert.Contains("public interface IShopActions", code);
        Assert.Contains("Task<Result<PurchaseResultDto>> PurchaseAsync(PurchaseRequest request, string idempotencyKey, CancellationToken cancellationToken);", code);
        Assert.Contains("Task<Result<ClickResultDto>> SendClicksAsync(ClickBatchRequest request, CancellationToken cancellationToken);", code);
        Assert.Contains("Task<Result<IReadOnlyList<ShopItemDto>>> ListItemsAsync(ItemQuery request, CancellationToken cancellationToken);", code);
        Assert.Contains("Task<Result> ResetDailyAsync(string? idempotencyKey, CancellationToken cancellationToken);", code);
    }

    [Fact]
    public void Endpoints_validate_then_call_the_interface_with_auth_idempotency_and_rate_limit()
    {
        var code = Generate()["Web/Generated/ShopActionApi.g.cs"];

        Assert.Contains("using Neo.Test.Application;", code);
        Assert.Contains("using Neo.Web.Idempotency;", code);
        Assert.Contains("public static RouteGroupBuilder MapShopActions(this IEndpointRouteBuilder app)", code);
        Assert.Contains("var group = app.MapGroup(ShopActionRoutes.Prefix).WithTags(\"Shop\");", code);
        Assert.Contains(
            "group.MapPost(\"purchases\", async (PurchaseRequest request, IShopActions actions, HttpContext http, CancellationToken ct)\n" +
            "            => new ValidationErrors().AddDataAnnotations(request).ToError() is { } invalid\n" +
            "                ? NeoResults.Problem(invalid, http)\n" +
            "                : NeoResults.From(await actions.PurchaseAsync(request, http.GetIdempotencyKey()!, ct), http))\n" +
            "            .WithName(\"Purchase\").RequireAuthorization().RequireIdempotency(required: true)\n" +
            "            .WithSummary(\"물건 사기\")\n" +
            "            .Produces<PurchaseResultDto>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status401Unauthorized);",
            code);
        Assert.Contains(".WithName(\"SendClicks\").RequireAuthorization().RequireRateLimiting(\"clicks\")", code);
        Assert.Contains("group.MapGet(\"items\", async ([AsParameters] ItemQuery request, IShopActions actions, HttpContext http, CancellationToken ct)", code);
        Assert.Contains(".WithName(\"ListItems\").AllowAnonymous()", code);
        Assert.Contains(".Produces<IReadOnlyList<ShopItemDto>>().ProducesValidationProblem();", code);
        Assert.Contains("=> NeoResults.From(await actions.ResetDailyAsync(http.GetIdempotencyKey(), ct), http))", code);
        Assert.Contains(".WithName(\"ResetDaily\").RequireAuthorization(\"Shop.Admin\").RequireIdempotency()", code);
        Assert.Contains(".Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);", code);
    }

    [Fact]
    public void Csharp_client_sends_with_source_generated_json_and_the_idempotency_key()
    {
        var files = Generate();
        var client = files["Client/Generated/ShopActionsClient.g.cs"];

        Assert.Contains("public sealed partial class ShopActionsClient", client);
        Assert.Contains(
            "public Task<ApiResult<PurchaseResultDto>> PurchaseAsync(PurchaseRequest request, string idempotencyKey, CancellationToken cancellationToken = default)\n" +
            "        => Client.SendAsync(HttpMethod.Post, ShopActionRoutes.Purchase, request, ShopClientJsonContext.Default.PurchaseRequest, ShopClientJsonContext.Default.PurchaseResultDto, new RequestOptions { IdempotencyKey = idempotencyKey ?? throw new ArgumentNullException(nameof(idempotencyKey)) }, cancellationToken);",
            client);
        Assert.Contains(
            "public Task<ApiResult<IReadOnlyList<ShopItemDto>>> ListItemsAsync(ItemQuery request, CancellationToken cancellationToken = default)\n" +
            "        => Client.GetAsync(new NeoQuery().Add(\"rarity\", request.Rarity).Add(\"maxPrice\", request.MaxPrice).AppendTo(ShopActionRoutes.ListItems), ShopClientJsonContext.Default.ShopItemDtoList, null, cancellationToken);",
            client);
        Assert.Contains(
            "public Task<ApiResult> ResetDailyAsync(string? idempotencyKey = null, CancellationToken cancellationToken = default)\n" +
            "        => Client.SendAsync(HttpMethod.Post, ShopActionRoutes.ResetDaily, null, null, idempotencyKey is null ? null : new RequestOptions { IdempotencyKey = idempotencyKey }, cancellationToken);",
            client);

        var context = files["Client/Generated/ShopClientJsonContext.g.cs"];
        Assert.Contains("[JsonSerializable(typeof(PurchaseRequest))]", context);
        Assert.Contains("[JsonSerializable(typeof(PurchaseResultDto))]", context);
        Assert.Contains("[JsonSerializable(typeof(IReadOnlyList<ShopItemDto>), TypeInfoPropertyName = \"ShopItemDtoList\")]", context);
        Assert.DoesNotContain("typeof(ItemQuery)", context);   // 쿼리 문자열로 보낸다

        Assert.Contains("public static ShopActionsClient ShopActions(this NeoClient client) => new(client);", files["Client/Generated/ShopNeoClientExtensions.g.cs"]);
    }

    [Fact]
    public void Ts_client_has_the_types_and_an_actions_class_with_the_same_contract()
    {
        var ts = Generate()["ts/generated/ShopApi.g.ts"];

        Assert.Contains("import type { ApiResult, NeoClient, RequestOptions } from \"@neo/game-client\";\nimport { NeoQuery } from \"@neo/game-client\";", ts);
        Assert.Contains("export interface PurchaseRequest {\n  /** (비어 있으면 안 됨, 최대 32자) */\n  itemCode: string;\n  /** (1 이상, 99 이하) */\n  count: number;\n}", ts);
        Assert.Contains("export interface ItemQuery {\n  rarity?: Rarity | null;", ts);
        Assert.Contains("export interface ShopItemDto {\n  code: string;\n  price: number;\n  rarity: Rarity;\n  note: string | null;\n}", ts);
        Assert.Contains("export const Rarity = {", ts);
        Assert.Contains("export const shopActionRoutes = {\n  purchase: \"api/shop/purchases\",", ts);
        Assert.Contains(
            "  purchase(request: PurchaseRequest, idempotencyKey: string, options?: RequestOptions): Promise<ApiResult<PurchaseResultDto>> {\n" +
            "    return this.client.post<PurchaseResultDto>(shopActionRoutes.purchase, request, { ...options, idempotencyKey });\n  }",
            ts);
        Assert.Contains(
            "  listItems(request: ItemQuery, options?: RequestOptions): Promise<ApiResult<ShopItemDto[]>> {\n" +
            "    const query = new NeoQuery()\n      .add(\"rarity\", request.rarity)\n      .add(\"maxPrice\", request.maxPrice);\n" +
            "    return this.client.get<ShopItemDto[]>(query.appendTo(shopActionRoutes.listItems), options);\n  }",
            ts);
        Assert.Contains(
            "  resetDaily(idempotencyKey?: string | null, options?: RequestOptions): Promise<ApiResult<void>> {\n" +
            "    return this.client.post<void>(shopActionRoutes.resetDaily, undefined, idempotencyKey ? { ...options, idempotencyKey } : options);\n  }",
            ts);
        Assert.Contains("    actions: new ShopActions(client),", ts);
        Assert.DoesNotContain("ApiPage", ts);
    }

    [Fact]
    public void Package_layout_puts_the_interface_in_core_and_skips_data_files_for_an_actions_only_domain()
    {
        var files = Generate(PackageConfig);

        Assert.Contains("Server/Generated/Core/IShopActions.g.cs", files.Keys);
        Assert.Contains("namespace Neo.Shop;", files["Server/Generated/Core/IShopActions.g.cs"]);
        Assert.DoesNotContain(files.Keys, k => k.Contains("DataSource", StringComparison.Ordinal) || k.Contains("GeneratedServices", StringComparison.Ordinal) || k.Contains("Procedures", StringComparison.Ordinal));
        Assert.DoesNotContain("using Neo.Shop.Application;", files["Server/Generated/Web/ShopActionApi.g.cs"]);
    }

    [Fact]
    public void Domain_with_entities_and_actions_keeps_both()
    {
        var files = Generate(body: ClientOutputTests.Body + """
            <Action name="ArchiveDone" api="POST items/archive-done">
              <Output name="ArchiveResultDto"><Field name="archived" type="int32" /></Output>
            </Action>
            """);

        Assert.Contains("Web/Generated/TodoItemApi.g.cs", files.Keys);
        Assert.Contains("Application/Generated/IShopActions.g.cs", files.Keys);
        Assert.Contains("Application/Generated/ShopGeneratedServices.g.cs", files.Keys);
        var ts = files["ts/generated/ShopApi.g.ts"];
        Assert.Contains("import type { ApiPage, ApiResult, NeoClient, RequestOptions } from \"@neo/game-client\";", ts);
        Assert.Contains("    todoItems: new TodoItemApi(client),", ts);
        Assert.Contains("    actions: new ShopActions(client),", ts);
        Assert.Contains("[JsonSerializable(typeof(ArchiveResultDto))]", files["Client/Generated/ShopClientJsonContext.g.cs"]);
    }

    [Theory]
    [InlineData("""<Action name="A" api="GET a" idempotency="required"><Output name="AOut"><Field name="x" type="int32" /></Output></Action>""", Codes.ActionRule)]
    [InlineData("""<Action name="A" api="POST a"><Input name="AIn"><Field name="x" type="int32" notBlank="true" /></Input></Action>""", Codes.ActionRule)]
    [InlineData("""<Action name="A" api="POST a"><Input name="AIn"><Field name="x" type="string(10)" min="1" /></Input></Action>""", Codes.ActionRule)]
    [InlineData("""<Action name="A" api="POST a"><Input name="AIn"><Field name="x" type="int32" min="5" max="1" /></Input></Action>""", Codes.ActionRule)]
    [InlineData("""<Action name="A" api="POST a"><Output name="AOut"><Field name="x" type="int32" min="1" /></Output></Action>""", Codes.ActionRule)]
    [InlineData("""<Action name="A" api="GET a"><Input name="AIn"><Field name="x" type="binary(max)" /></Input></Action>""", Codes.ActionRule)]
    [InlineData("""<Action name="A" api="POST a" /><Action name="B" api="POST a" />""", Codes.ActionRule)]
    [InlineData("""<Action name="A" api="POST a" /><Action name="A" api="POST b" />""", Codes.DuplicateName)]
    [InlineData("""<Action name="A" api="POST a"><Input name="Same"><Field name="x" type="int32" /></Input><Output name="Same"><Field name="y" type="int32" /></Output></Action>""", Codes.DuplicateName)]
    [InlineData("""<Action name="A" api="POST a"><Input name="AIn"><Field name="x" type="enum:Nope" /></Input></Action>""", Codes.UnknownEnum)]
    [InlineData("""<Action name="A" api="POST a"><Returns codes="7" /></Action>""", Codes.ErrorCodeRule)]
    public void Invalid_actions_are_reported(string body, string code)
    {
        using var m = new TestModel(Config).Domain(body, name: "Shop", prefix: "SH");
        ResultAssert.HasError(m.Analyze(), code);
    }

    [Fact]
    public void Action_name_must_not_clash_with_an_entity_operation_id()
    {
        using var m = new TestModel(Config).Domain(ClientOutputTests.Body + """<Action name="GetTodoItems" api="POST x" />""", name: "Shop", prefix: "SH");
        ResultAssert.HasError(m.Analyze(), Codes.DuplicateOperationId);
    }

    [Fact]
    public void Route_parameters_are_rejected_by_the_schema()
    {
        using var m = new TestModel(Config).Domain("""<Action name="A" api="POST items/{id}" />""", name: "Shop", prefix: "SH");
        ResultAssert.HasError(m.Analyze(), Codes.XsdViolation);
    }

    /// <summary>예시 모델(samples/Clicker/model)을 다시 생성해도 커밋된 파일과 같아야 한다 — 생성기를 바꾸면 예시도 다시 만든다.</summary>
    [Fact]
    public void Clicker_sample_generated_files_are_up_to_date()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Neo.net.sln"))) root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("저장소 루트를 찾지 못했습니다.");
        var result = Pipeline.Analyze(Path.Combine(root, "samples", "Clicker", "model"), allowDrop: false);
        ResultAssert.NoErrors(result);
        var d = new DiagnosticBag();
        var changes = new Generator(result).Run(check: true, d);
        Assert.False(d.HasErrors, string.Join(Environment.NewLine, d.Items));
        Assert.True(changes.Count == 0, "dotnet run --project tools/Neo.CodeGen -- generate samples/Clicker/model 로 다시 생성하세요: " + string.Join(", ", changes.Select(c => c.FullPath)));
    }
}
