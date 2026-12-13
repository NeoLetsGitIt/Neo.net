using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>
/// client 출력 (§11.6): Neo.Client 기반 &lt;엔티티&gt;ApiClient · 소스 생성 JSON 컨텍스트 · NeoClient 확장.
/// 설정에 client 가 없으면 아무것도 만들지 않는다 (기존 출력 그대로).
/// </summary>
public sealed class ClientOutputTests
{
    private const string Config = """
        { "layout": "service", "data": "ef", "namespace": "Neo.Test", "root": ".",
          "outputs": {
            "contracts": "Contracts/Generated", "application": "Application/Generated",
            "infrastructure": "Infrastructure/Generated", "web": "Web/Generated", "client": "Client/Generated" } }
        """;

    internal const string Body = """
        <Enum name="Priority" type="uint8">
          <Value name="Low" value="0" />
          <Value name="High" value="1" />
        </Enum>
        <Entity id="1" name="TodoList" plural="TodoLists">
          <Field id="1" name="list_id" type="int32" key="true" identity="true" />
          <Field id="2" name="name" type="string(100)" />
          <Field id="3" name="row_version" type="rowversion" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
            <List sort="name" options="name" />
          </Procedures>
          <Api mode="crud" route="lists" ifMatch="required" />
        </Entity>
        <Entity id="2" name="TodoItem" plural="TodoItems">
          <Field id="1" name="item_id" type="int32" key="true" identity="true" />
          <Field id="2" name="list_id" type="int32" />
          <Field id="3" name="title" type="string(200)" />
          <Field id="4" name="priority" type="enum:Priority" />
          <Field id="5" name="due_time" type="datetime" nullable="true" />
          <Reference name="FK_TodoItem_list" fields="list_id" entity="TodoList" onDelete="cascade" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
            <List search="title" filter="list_id:exists,priority:in,due_time:range:null" />
          </Procedures>
          <Api mode="crud" route="items" />
        </Entity>
        <Entity id="3" name="ItemTag" plural="ItemTags">
          <Field id="1" name="item_id" type="int32" key="true" />
          <Field id="2" name="tag" type="string(50)" key="true" />
          <Field id="3" name="note" type="string(100)" nullable="true" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
          </Procedures>
          <Api mode="readonly" route="item-tags" />
        </Entity>
        <Entity id="4" name="AuditRow" plural="AuditRows">
          <Field id="1" name="audit_id" type="int64" key="true" identity="true" />
          <Field id="2" name="what" type="string(100)" />
          <Procedures>
            <Crud ops="Get,List,Insert" />
          </Procedures>
        </Entity>
        """;

    private static (Dictionary<string, string> Files, DiagnosticBag Diagnostics) Generate(string config = Config, string body = Body)
    {
        using var m = new TestModel(config).Domain(body);
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        var d = new DiagnosticBag();
        new Generator(result).Run(check: false, d);
        Assert.False(d.HasErrors, string.Join(Environment.NewLine, d.Items));

        var files = Directory.GetFiles(m.Directory, "*.g.*", SearchOption.AllDirectories)
            .ToDictionary(
                p => Path.GetRelativePath(m.Directory, p).Replace('\\', '/'),
                p => File.ReadAllText(p).Replace("\r\n", "\n", StringComparison.Ordinal));
        return (files, d);
    }

    [Fact]
    public void Client_files_are_generated_only_for_api_entities()
    {
        var client = Generate().Files.Keys.Where(k => k.StartsWith("Client/", StringComparison.Ordinal)).Order().ToList();

        Assert.Equal(
            [
                "Client/Generated/ItemTagApiClient.g.cs", "Client/Generated/TestClientJsonContext.g.cs", "Client/Generated/TestNeoClientExtensions.g.cs",
                "Client/Generated/TodoItemApiClient.g.cs", "Client/Generated/TodoListApiClient.g.cs",
            ],
            client);   // AuditRow 는 Api 가 없다
    }

    [Fact]
    public void Without_a_client_output_nothing_changes()
    {
        var withClient = Generate().Files;
        var without = Generate(Config.Replace(""", "client": "Client/Generated" """, " ", StringComparison.Ordinal)).Files;

        Assert.DoesNotContain(without.Keys, k => k.StartsWith("Client/", StringComparison.Ordinal));
        foreach (var (path, content) in without) Assert.Equal(withClient[path], content);
    }

    [Fact]
    public void List_sends_search_filters_and_paging_as_query_parameters()
    {
        var client = Generate().Files["Client/Generated/TodoItemApiClient.g.cs"];

        Assert.Contains("public sealed partial class TodoItemApiClient", client);
        Assert.Contains(
            "public Task<ApiResult<ApiPage<TodoItemDto>>> ListAsync(string? q = null, int? listId = null, IEnumerable<Priority>? priority = null, DateTime? dueTimeFrom = null, DateTime? dueTimeTo = null, bool? dueTimeIsNull = null, int? page = null, int? size = null, CancellationToken cancellationToken = default)",
            client);
        Assert.Contains(
            "new NeoQuery().Add(\"q\", q).Add(\"listId\", listId).AddEach(\"priority\", priority).Add(\"dueTimeFrom\", dueTimeFrom).Add(\"dueTimeTo\", dueTimeTo).Add(\"dueTimeIsNull\", dueTimeIsNull).Add(\"page\", page).Add(\"size\", size).AppendTo(TestRoutes.TodoItems)",
            client);
        Assert.Contains("TestClientJsonContext.Default.TodoItemDtoPage", client);
    }

    [Fact]
    public void Writes_use_source_generated_types_and_if_match()
    {
        var files = Generate().Files;
        var lists = files["Client/Generated/TodoListApiClient.g.cs"];

        Assert.Contains("Client.SendAsync(HttpMethod.Post, TestRoutes.TodoLists, request, TestClientJsonContext.Default.SaveTodoListRequest, TestClientJsonContext.Default.TodoListDto, null, cancellationToken)", lists);
        Assert.Contains("public Task<ApiResult<TodoListDto>> UpdateAsync(int listId, SaveTodoListRequest request, long? rowVersion = null, CancellationToken cancellationToken = default)", lists);
        Assert.Contains("IfMatch(rowVersion), cancellationToken)", lists);
        Assert.Contains("이 엔티티는 필수 (없으면 428)", lists);   // ifMatch="required"
        Assert.Contains("public Task<ApiResult> DeleteAsync(int listId, long? rowVersion = null, CancellationToken cancellationToken = default)", lists);
        Assert.Contains("public Task<ApiResult<IReadOnlyList<TodoListOption>>> ListOptionsAsync(CancellationToken cancellationToken = default)", lists);
        Assert.Contains("AppendTo(TestRoutes.TodoLists + \"/options\"), TestClientJsonContext.Default.TodoListOptionList", lists);

        // 버전이 없는 엔티티는 rowVersion 인자가 없다
        var items = files["Client/Generated/TodoItemApiClient.g.cs"];
        Assert.Contains("public Task<ApiResult<TodoItemDto>> UpdateAsync(int itemId, SaveTodoItemRequest request, CancellationToken cancellationToken = default)", items);
        Assert.DoesNotContain("IfMatch(", items);
    }

    [Fact]
    public void Readonly_api_and_composite_keys()
    {
        var tags = Generate().Files["Client/Generated/ItemTagApiClient.g.cs"];

        Assert.Contains("public Task<ApiResult<ItemTagDto>> GetAsync(int itemId, string tag, CancellationToken cancellationToken = default)", tags);
        Assert.Contains("TestRoutes.ItemTag(itemId, tag)", tags);
        Assert.DoesNotContain("CreateAsync", tags);   // mode="readonly"
        Assert.DoesNotContain("DeleteAsync", tags);
    }

    [Fact]
    public void Json_context_lists_every_wire_type_and_extensions_expose_clients()
    {
        var files = Generate().Files;
        var context = files["Client/Generated/TestClientJsonContext.g.cs"];

        Assert.Contains("[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]", context);
        Assert.Contains("[JsonSerializable(typeof(ApiPage<TodoItemDto>), TypeInfoPropertyName = \"TodoItemDtoPage\")]", context);
        Assert.Contains("[JsonSerializable(typeof(IReadOnlyList<TodoListOption>), TypeInfoPropertyName = \"TodoListOptionList\")]", context);
        Assert.Contains("[JsonSerializable(typeof(SaveTodoItemRequest))]", context);
        Assert.DoesNotContain("SaveItemTagRequest", context);   // 읽기 전용
        Assert.Contains("public sealed partial class TestClientJsonContext : JsonSerializerContext", context);

        Assert.Contains("public static TodoItemApiClient TodoItems(this NeoClient client) => new(client);", files["Client/Generated/TestNeoClientExtensions.g.cs"]);
    }

    [Fact]
    public void Routes_are_netstandard_compatible()
    {
        var routes = Generate().Files["Contracts/Generated/TestRoutes.g.cs"];

        Assert.Contains("=> FormattableString.Invariant($\"api/test/item-tags/{itemId}/{Uri.EscapeDataString(tag)}\");", routes);
        Assert.DoesNotContain("string.Create", routes);   // .NET 6+ 전용
    }

    [Fact]
    public void Date_fields_warn_that_contracts_cannot_target_netstandard()
    {
        var (_, d) = Generate(body: Body.Replace("type=\"datetime\"", "type=\"date\"", StringComparison.Ordinal));

        Assert.Contains(d.Items, x => x.Severity == Severity.Warning && x.Code == Codes.ClientRule && x.Message.Contains("TodoItem.due_time", StringComparison.Ordinal));
    }

    [Fact]
    public void Client_output_is_a_known_output_name()
    {
        using var m = new TestModel("""{ "layout": "package", "namespace": "Test", "root": ".", "outputs": { "client": "c" } }""").Domain(Body);
        ResultAssert.NoErrors(m.Analyze());
    }
}
