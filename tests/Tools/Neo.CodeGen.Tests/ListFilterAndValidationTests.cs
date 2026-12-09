using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>
/// 목록 거르기 (<c>&lt;List filter="…"&gt;</c>) — 쿼리 매개변수 · 서비스 · 저장소(EF · SP) · SP 3개 엔진,
/// 요청 검증 속성 (<c>notBlank</c> · <c>minLength</c>).
/// </summary>
public sealed class ListFilterAndValidationTests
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
          <Field id="2" name="name" type="string(100)" notBlank="true" minLength="2" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
          </Procedures>
          <Api mode="crud" route="lists" />
        </Entity>
        <Entity id="2" name="TodoItem" plural="TodoItems">
          <Field id="1" name="item_id" type="int32" key="true" identity="true" />
          <Field id="2" name="list_id" type="int32" />
          <Field id="3" name="title" type="string(200)" notBlank="true" />
          <Field id="4" name="memo" type="string(500)" nullable="true" minLength="3" />
          <Field id="5" name="is_done" type="bool" />
          <Field id="6" name="priority" type="enum:Priority" />
          <Reference name="FK_TodoItem_list" fields="list_id" entity="TodoList" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
            <List search="title" filter="list_id,is_done,priority" />
          </Procedures>
          <Api mode="crud" route="items" />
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

    [Fact]
    public void Filters_become_query_parameters_through_service_and_ef_repository()
    {
        var files = Generate(EfConfig);
        const string parameters = "string? search, int? listId, bool? isDone, Priority? priority, PageRequest page";

        Assert.Contains("async (string? q, int? listId, bool? isDone, Priority? priority, int? page, int? size, ITodoItemService service", files["Web/Generated/TodoItemApi.g.cs"]);
        Assert.Contains("service.ListAsync(q, listId, isDone, priority, new PageRequest(", files["Web/Generated/TodoItemApi.g.cs"]);
        Assert.Contains(parameters, files["Application/Generated/TodoItemService.g.cs"]);
        Assert.Contains("repository.ListAsync(search, listId, isDone, priority, page,", files["Application/Generated/TodoItemService.g.cs"]);
        Assert.Contains(parameters, files["Application/Generated/ITodoItemRepository.g.cs"]);

        var repo = files["Infrastructure/Generated/TodoItemRepository.g.cs"];
        Assert.Contains("if (listId is not null) query = query.Where(x => x.ListId == listId);", repo);
        Assert.Contains("if (isDone is not null) query = query.Where(x => x.IsDone == isDone);", repo);
        Assert.Contains("if (priority is not null) query = query.Where(x => x.Priority == priority);", repo);
        // 거르기는 개수 · 페이지보다 먼저
        Assert.True(repo.IndexOf("query.Where(x => x.Priority", StringComparison.Ordinal) < repo.IndexOf("CountAsync", StringComparison.Ordinal));

        // 거르기가 없는 엔티티는 그대로
        Assert.Contains("ListAsync(PageRequest page,", files["Application/Generated/TodoListService.g.cs"]);
    }

    [Fact]
    public void Filters_become_procedure_parameters_in_every_engine_in_the_same_order()
    {
        var files = Generate(ProcConfig);

        var procedures = files["Infrastructure/Generated/TestProcedures.g.cs"];
        var list = procedures[procedures.IndexOf("uspTestListTodoItems", StringComparison.Ordinal)..];
        Assert.Matches("""new\("search".*\s+new\("list_id".*\s+new\("is_done".*\s+new\("priority".*\s+new\("offset""", list);
        Assert.Contains("[\"list_id\"] = listId, [\"is_done\"] = isDone, [\"priority\"] = priority, [\"offset\"] = page.Skip", files["Infrastructure/Generated/TodoItemRepository.g.cs"]);

        var sqlServer = files["db/sqlserver/uspTestListTodoItems.g.sql"];
        Assert.Contains("@ListId\tINT\t= NULL", sqlServer);
        Assert.Contains("(@IsDone IS NULL OR [is_done] = @IsDone)", sqlServer);
        Assert.Contains("AND\t\t(@ListId IS NULL OR [list_id] = @ListId)", sqlServer);

        var postgres = files.Single(f => f.Key.StartsWith("db/postgresql/", StringComparison.Ordinal) && f.Key.Contains("list_todo_items", StringComparison.Ordinal)).Value;
        Assert.Contains("p_list_id  integer DEFAULT NULL", postgres);
        Assert.Contains("AND    (p_is_done IS NULL OR t.is_done = p_is_done)", postgres);

        var mysql = files.Single(f => f.Key.StartsWith("db/mysql/", StringComparison.Ordinal) && f.Key.Contains("list_todo_items", StringComparison.Ordinal)).Value;
        // MySQL 은 위치로 부른다 — search, 거르기, offset 순서
        Assert.Matches("""p_search[^\n]*\n[^\n]*p_list_id[^\n]*\n[^\n]*p_is_done[^\n]*\n[^\n]*p_priority[^\n]*\n[^\n]*p_offset""", mysql);
        Assert.Contains("(p_priority IS NULL OR t.priority = p_priority)", mysql);
    }

    [Fact]
    public void NotBlank_and_minLength_become_request_validation()
    {
        var files = Generate(EfConfig);

        var list = files["Contracts/Generated/SaveTodoListRequest.g.cs"];
        Assert.Contains("    [Required]\n    [MinLength(2)]\n    [StringLength(100)]\n    public string Name", list);

        var item = files["Contracts/Generated/SaveTodoItemRequest.g.cs"];
        Assert.Contains("    [Required]\n    [StringLength(200)]\n    public string Title", item);
        Assert.Contains("    [MinLength(3)]\n    [StringLength(500)]\n    public string? Memo", item);
        Assert.DoesNotContain("AllowEmptyStrings", item);
    }

    [Theory]
    [InlineData("""<Field id="9" name="x" type="int32" notBlank="true" />""")]
    [InlineData("""<Field id="9" name="x" type="string(10)" nullable="true" notBlank="true" />""")]
    [InlineData("""<Field id="9" name="x" type="string(10)" minLength="11" />""")]
    public void Validation_attribute_rules(string field)
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace("""<Field id="5" name="is_done" type="bool" />""", """<Field id="5" name="is_done" type="bool" />""" + "\n" + field, StringComparison.Ordinal));

        ResultAssert.HasError(m.Analyze(), Codes.ApiRule);
    }

    [Theory]
    [InlineData("memo")]                 // string(500) 은 되지만 없는 필드
    [InlineData("nope")]
    [InlineData("is_done,is_done")]
    [InlineData("title,page")]
    public void Filter_rules(string filter)
    {
        var body = Body.Replace("""filter="list_id,is_done,priority" """, $"""filter="{filter}" """, StringComparison.Ordinal);
        if (filter == "memo") body = body.Replace("""type="string(500)" nullable="true" minLength="3" """, """type="string(max)" nullable="true" """, StringComparison.Ordinal);
        if (filter.Contains("page", StringComparison.Ordinal)) body = body.Replace("""<Field id="6" name="priority" type="enum:Priority" />""", """<Field id="6" name="priority" type="enum:Priority" /><Field id="7" name="page" type="int32" />""", StringComparison.Ordinal);
        using var m = new TestModel(EfConfig).Domain(body);

        var result = m.Analyze();
        Assert.True(result.Diagnostics.HasErrors, TestModel.Describe(result));
    }
}
