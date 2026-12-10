using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>
/// 목록 거르기 연산 (<c>필드:in · range · null · exists</c>), 정렬의 nulls first · last, 드롭다운 목록(<c>options</c>),
/// If-Match 필수 (<c>ifMatch="required"</c> → 428), 복합 키 CRUD.
/// </summary>
public sealed class ListOperatorTests
{
    private const string EfConfig = """
        { "layout": "service", "data": "ef", "namespace": "Neo.Test", "root": ".",
          "outputs": {
            "contracts": "Contracts/Generated", "application": "Application/Generated",
            "infrastructure": "Infrastructure/Generated", "web": "Web/Generated" } }
        """;

    private const string ProcConfig = """
        { "layout": "service", "namespace": "Neo.Test", "root": ".",
          "outputs": {
            "contracts": "Contracts/Generated", "application": "Application/Generated",
            "infrastructure": "Infrastructure/Generated", "web": "Web/Generated",
            "sqlserver": "db/sqlserver", "postgresql": "db/postgresql", "mysql": "db/mysql" } }
        """;

    private const string Body = """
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
          <Field id="5" name="due_date" type="date" nullable="true" />
          <Reference name="FK_TodoItem_list" fields="list_id" entity="TodoList" onDelete="cascade" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
            <List search="title" filter="list_id:exists,priority:in,due_date:range:null" sort="due_date nulls last,priority desc" />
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
          <Api mode="crud" route="item-tags" />
        </Entity>
        """;

    private static Dictionary<string, string> Generate(string config, string body = Body)
    {
        using var m = new TestModel(config).Domain(body);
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

    private static string Snake(Dictionary<string, string> files, string engine, string name)
        => files.Single(f => f.Key.StartsWith($"db/{engine}/", StringComparison.Ordinal) && f.Key.Contains(name, StringComparison.Ordinal)).Value;

    [Fact]
    public void Filter_operators_become_query_parameters()
    {
        var files = Generate(EfConfig);
        const string parameters = "int? listId, Priority[]? priority, DateOnly? dueDateFrom, DateOnly? dueDateTo, bool? dueDateIsNull";

        Assert.Contains("async (string? q, " + parameters + ", int? page, int? size", files["Web/Generated/TodoItemApi.g.cs"]);
        Assert.Contains("service.ListAsync(q, listId, priority, dueDateFrom, dueDateTo, dueDateIsNull, new PageRequest(", files["Web/Generated/TodoItemApi.g.cs"]);
        Assert.Contains(parameters, files["Application/Generated/ITodoItemRepository.g.cs"]);
    }

    [Fact]
    public void Ef_repository_applies_filter_operators_and_nulls_order()
    {
        var repo = Generate(EfConfig)["Infrastructure/Generated/TodoItemRepository.g.cs"];

        Assert.Contains("if (listId is not null) query = query.Where(x => x.ListId == listId);", repo);
        Assert.Contains("if (priority is { Length: > 0 }) query = query.Where(x => priority.Contains(x.Priority));", repo);
        Assert.Contains("if (dueDateFrom is not null) query = query.Where(x => x.DueDate >= dueDateFrom.Value);", repo);
        Assert.Contains("if (dueDateTo is not null) query = query.Where(x => x.DueDate <= dueDateTo.Value);", repo);
        Assert.Contains("if (dueDateIsNull is not null) query = dueDateIsNull.Value ? query.Where(x => x.DueDate == null) : query.Where(x => x.DueDate != null);", repo);
        Assert.Contains(".OrderBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenByDescending(x => x.Priority).ThenBy(x => x.ItemId)", repo);
    }

    [Fact]
    public void Exists_filter_checks_the_parent_first()
    {
        var files = Generate(EfConfig);

        var service = files["Application/Generated/TodoItemService.g.cs"];
        Assert.Contains("internal sealed partial class TodoItemService(ITodoItemRepository repository, ITodoListRepository todoListRepository)", service);
        Assert.Contains("if (listId is not null && await todoListRepository.GetAsync(listId.Value, cancellationToken: cancellationToken).ConfigureAwait(false) is { IsSuccess: false } missingTodoList)", service);
        Assert.Contains("return Result.Failure<PagedResult<TodoItemDto>>(missingTodoList.Error);", service);
        Assert.Contains(".ProducesProblem(StatusCodes.Status404NotFound)", files["Web/Generated/TodoItemApi.g.cs"]);
    }

    [Fact]
    public void Procedures_apply_filter_operators_and_nulls_order_in_every_engine()
    {
        var files = Generate(ProcConfig);

        var repo = files["Infrastructure/Generated/TodoItemRepository.g.cs"];
        Assert.Contains("[\"priority_in\"] = priority is { Length: > 0 } ? string.Join(\",\", priority.Select(v => ((byte)v).ToString(System.Globalization.CultureInfo.InvariantCulture))) : null", repo);
        Assert.Contains("[\"due_date_from\"] = dueDateFrom, [\"due_date_to\"] = dueDateTo, [\"due_date_is_null\"] = dueDateIsNull", repo);

        var procedures = files["Infrastructure/Generated/TestProcedures.g.cs"];
        var list = procedures[procedures.IndexOf("uspTestListTodoItems", StringComparison.Ordinal)..];
        Assert.Matches("""new\("search".*\s+new\("list_id".*\s+new\("priority_in", DbType.String, Size: 4000\).*\s+new\("due_date_from".*\s+new\("due_date_to".*\s+new\("due_date_is_null", DbType.Boolean\).*\s+new\("offset""", list);

        var sqlServer = files["db/sqlserver/uspTestListTodoItems.g.sql"];
        Assert.Contains("@PriorityIn\tNVARCHAR(4000)\t= NULL", sqlServer);
        Assert.Contains("(@PriorityIn IS NULL OR [priority] IN (SELECT CAST(value AS TINYINT) FROM STRING_SPLIT(@PriorityIn, N',')))", sqlServer);
        Assert.Contains("(@DueDateFrom IS NULL OR [due_date] >= @DueDateFrom)", sqlServer);
        Assert.Contains("(@DueDateIsNull IS NULL OR (@DueDateIsNull = 1 AND [due_date] IS NULL) OR (@DueDateIsNull = 0 AND [due_date] IS NOT NULL))", sqlServer);
        Assert.Contains("ORDER BY CASE WHEN [due_date] IS NULL THEN 1 ELSE 0 END, [due_date] ASC, [priority] DESC, [item_id] ASC", sqlServer);

        var pg = Snake(files, "postgresql", "list_todo_items");
        Assert.Contains("(p_priority_in IS NULL OR t.priority = ANY (string_to_array(p_priority_in, ',')::smallint[]))", pg);
        Assert.Contains("(p_due_date_is_null IS NULL OR (t.due_date IS NULL) = p_due_date_is_null)", pg);
        Assert.Contains("ORDER  BY t.due_date NULLS LAST, t.priority DESC, t.item_id", pg);

        var my = Snake(files, "mysql", "list_todo_items");
        Assert.Matches("""p_search[^\n]*\n[^\n]*p_list_id[^\n]*\n[^\n]*p_priority_in[^\n]*\n[^\n]*p_due_date_from[^\n]*\n[^\n]*p_due_date_to[^\n]*\n[^\n]*p_due_date_is_null[^\n]*\n[^\n]*p_offset""", my);
        Assert.Contains("(p_priority_in IS NULL OR FIND_IN_SET(t.priority, p_priority_in) > 0)", my);
        Assert.Contains("ORDER  BY (t.due_date IS NULL) ASC, t.due_date ASC, t.priority DESC, t.item_id ASC", my);
    }

    [Fact]
    public void Options_list_returns_key_and_label()
    {
        var files = Generate(EfConfig);

        Assert.Contains("public sealed record TodoListOption(", files["Contracts/Generated/TodoListOption.g.cs"]);
        var service = files["Application/Generated/TodoListService.g.cs"];
        Assert.Contains("Task<Result<IReadOnlyList<TodoListOption>>> ListOptionsAsync(CancellationToken cancellationToken = default)", service);
        Assert.Contains("new PageRequest(1, PageRequest.MaxSize)", service);
        Assert.Contains("neo.error.too_many_options", service);
        Assert.Contains("new TodoListOption(x.ListId, x.Name)", service);

        var api = files["Web/Generated/TodoListApi.g.cs"];
        Assert.Contains("group.MapGet(\"options\"", api);
        Assert.Contains(".WithName(\"GetTodoListOptions\")", api);
    }

    [Fact]
    public void Required_if_match_answers_428_without_a_version()
    {
        var api = Generate(EfConfig)["Web/Generated/TodoListApi.g.cs"];

        Assert.Equal(2, Count(api, "!NeoResults.HasIfMatchVersion(ifMatch) ? NeoResults.PreconditionRequired(http)"));
        Assert.Contains("StatusCodes.Status428PreconditionRequired", api);
        Assert.DoesNotContain("HasIfMatchVersion", Generate(EfConfig)["Web/Generated/TodoItemApi.g.cs"]);
    }

    [Fact]
    public void Composite_key_entities_get_crud_routes()
    {
        var files = Generate(EfConfig);

        var api = files["Web/Generated/ItemTagApi.g.cs"];
        Assert.Contains("\"{itemId:int}/{tag}\"", api);
        Assert.Contains("Task<Result<ItemTagDto>> GetAsync(int itemId, string tag,", files["Application/Generated/ItemTagService.g.cs"]);
        var repo = files["Infrastructure/Generated/ItemTagRepository.g.cs"];
        Assert.Contains("FirstOrDefaultAsync(x => x.ItemId == itemId && x.Tag == tag,", repo);
        Assert.Contains("EfStore.NotFound(\"ItemTag\", itemId, tag)", repo);

        var sql = Generate(ProcConfig)["db/sqlserver/uspTestDeleteItemTag.g.sql"];
        Assert.Contains("[item_id] = @ItemId AND [tag] = @Tag", sql);
    }

    [Theory]
    [InlineData("title:range")]           // 문자열 범위
    [InlineData("list_id:null")]          // nullable 아님
    [InlineData("title:exists")]          // 외래 키 아님
    [InlineData("priority:in:eq")]        // in 과 eq 함께
    [InlineData("due_date,due_date:null")] // 같은 필드 두 번
    public void Filter_operator_rules(string filter)
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace("list_id:exists,priority:in,due_date:range:null", filter, StringComparison.Ordinal));

        ResultAssert.HasError(m.Analyze(), Codes.ListRule);
    }

    [Fact]
    public void Procedure_mode_in_filter_takes_numbers_only()
    {
        using var m = new TestModel(ProcConfig).Domain(Body.Replace("priority:in", "title:in", StringComparison.Ordinal));

        ResultAssert.HasError(m.Analyze(), Codes.ListRule);
        using var ef = new TestModel(EfConfig).Domain(Body.Replace("priority:in", "title:in", StringComparison.Ordinal));
        ResultAssert.NoErrors(ef.Analyze());
    }

    [Fact]
    public void If_match_required_needs_a_rowversion()
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace("""<Field id="3" name="row_version" type="rowversion" />""", "", StringComparison.Ordinal));

        ResultAssert.HasError(m.Analyze(), Codes.ApiRule);
    }

    [Fact]
    public void Nulls_on_a_required_field_is_a_warning()
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace("priority desc", "priority desc nulls first", StringComparison.Ordinal));

        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        ResultAssert.HasWarning(result, Codes.ListRule);
    }

    [Fact]
    public void Options_field_must_exist()
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace("""options="name" """, """options="nope" """, StringComparison.Ordinal));

        Assert.True(m.Analyze().Diagnostics.HasErrors);
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
