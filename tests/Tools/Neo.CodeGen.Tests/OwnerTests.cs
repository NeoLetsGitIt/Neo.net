using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>
/// 소유자 필드 (<c>owner="true"</c>, data "ef"): 추가할 때 로그인 사용자 ID 를 넣고, 조회 · 수정 · 삭제는 그 사용자의 행만 다룬다.
/// 남의 부모를 가리키는 외래 키는 409 (외래 키 위반과 같게).
/// </summary>
public sealed class OwnerTests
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
        <Entity id="1" name="TodoList" plural="TodoLists">
          <Field id="1" name="list_id" type="int32" key="true" identity="true" />
          <Field id="2" name="owner_id" type="string(450)" owner="true" />
          <Field id="3" name="name" type="string(100)" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
            <List search="name" />
          </Procedures>
          <Api mode="crud" route="lists" />
        </Entity>
        <Entity id="2" name="TodoItem" plural="TodoItems">
          <Field id="1" name="item_id" type="int32" key="true" identity="true" />
          <Field id="2" name="list_id" type="int32" />
          <Field id="3" name="parent_list_id" type="int32" nullable="true" />
          <Field id="4" name="owner_id" type="string(450)" owner="true" api="read" />
          <Field id="5" name="title" type="string(200)" />
          <Reference name="FK_TodoItem_list" fields="list_id" entity="TodoList" onDelete="cascade" />
          <Reference name="FK_TodoItem_parent_list" fields="parent_list_id" entity="TodoList" onDelete="restrict" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
          </Procedures>
          <Api mode="crud" route="items" />
        </Entity>
        """;

    private static Dictionary<string, string> Generate(string body = Body, string config = EfConfig)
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
    public void Owner_is_not_in_the_request_and_hidden_from_the_response_by_default()
    {
        var files = Generate();

        Assert.DoesNotContain("OwnerId", files["Contracts/Generated/SaveTodoListRequest.g.cs"]);
        Assert.DoesNotContain("OwnerId", files["Contracts/Generated/TodoListDto.g.cs"]);      // 생략 = api none
        Assert.DoesNotContain("OwnerId", files["Contracts/Generated/SaveTodoItemRequest.g.cs"]);
        Assert.Contains("string OwnerId", files["Contracts/Generated/TodoItemDto.g.cs"]);   // api="read" 면 응답에
    }

    [Fact]
    public void Repository_fills_the_owner_and_filters_every_query_by_it()
    {
        var repo = Generate()["Infrastructure/Generated/TodoListRepository.g.cs"];

        Assert.Contains("using Neo.Core.Abstractions;", repo);
        Assert.Contains("internal sealed partial class TodoListRepository(DbContext db, IOwnerScope owners) : ITodoListRepository", repo);
        Assert.Contains("var dataOwner = owners.Current;", repo);
        Assert.Contains("if (dataOwner.IsAnonymous) return Result.Failure<TodoListDto>(Error.Unauthorized());", repo);
        Assert.Contains("if (dataOwner.IsAnonymous) return Result.Failure<PagedResult<TodoListDto>>(Error.Unauthorized());", repo);
        Assert.Contains("if (dataOwner.IsAnonymous) return Result.Failure(Error.Unauthorized());", repo);
        // 추가는 사용자 ID 가 꼭 있어야 한다 (모든 사용자 범위만으로는 안 된다)
        Assert.Contains("if (dataOwner.UserId is not { } currentUserId) return Result.Failure<TodoListDto>(Error.Unauthorized());", repo);
        Assert.Contains("var query = Owned(Rows.AsNoTracking(), dataOwner);", repo);
        Assert.Contains("OwnerId = currentUserId,", repo);
        Assert.Contains("if (owner.All) return rows;", repo);
        Assert.Contains("return rows.Where(x => x.OwnerId == userId);", repo);
        // Get · Update · Delete: 남의 행은 찾지 못한다 (404)
        Assert.Contains("await Owned(Rows.AsNoTracking(), dataOwner).FirstOrDefaultAsync(x => x.ListId == listId,", repo);
        Assert.Equal(2, Count(repo, "await Owned(Rows, dataOwner).FirstOrDefaultAsync(x => x.ListId == listId,"));
        Assert.DoesNotContain("request.OwnerId", repo);
        Assert.Contains("services.TryAddScoped<IOwnerScope, OwnerScope>();", Generate()["Infrastructure/Generated/TestGeneratedServices.g.cs"]);
    }

    [Fact]
    public void Repository_rejects_a_reference_to_someone_elses_parent()
    {
        var repo = Generate()["Infrastructure/Generated/TodoItemRepository.g.cs"];

        // 추가 · 수정 각각 두 외래 키를 검사한다. nullable 외래 키는 값이 있을 때만
        Assert.Equal(2, Count(repo, "if (!dataOwner.All && !await db.Set<TodoListEntity>().AnyAsync(p => p.ListId == request.ListId && p.OwnerId == dataOwner.UserId, cancellationToken).ConfigureAwait(false))"));
        Assert.Equal(2, Count(repo, "if (!dataOwner.All && request.ParentListId != null && !await db.Set<TodoListEntity>().AnyAsync(p => p.ListId == request.ParentListId && p.OwnerId == dataOwner.UserId, cancellationToken).ConfigureAwait(false))"));
        Assert.Equal(4, Count(repo, "return Result.Failure<TodoItemDto>(EfStore.ReferenceViolation());"));
    }

    [Fact]
    public void Owner_gets_an_index_unless_one_already_leads_with_it()
    {
        Assert.Contains("HasDatabaseName(\"IX_TodoItem_owner_id\")", Generate()["Infrastructure/Generated/TodoItemEntity.g.cs"]);

        var covered = Generate(WithUnique(""))["Infrastructure/Generated/TodoListEntity.g.cs"];
        Assert.Contains("UX_TodoList_owner_name", covered);
        Assert.DoesNotContain("IX_TodoList_owner_id", covered);
    }

    [Theory]
    [InlineData("""type="int32" owner="true" """)]
    [InlineData("""type="string(450)" owner="true" nullable="true" """)]
    [InlineData("""type="string(max)" owner="true" """)]
    [InlineData("""type="string(450)" owner="true" defaultValue="x" """)]
    public void Owner_field_rules(string attributes)
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace("""type="string(450)" owner="true" />""", attributes + "/>", StringComparison.Ordinal));

        ResultAssert.HasError(m.Analyze(), Codes.OwnerRule);
    }

    [Fact]
    public void Owner_cannot_be_written_by_the_request()
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace("""owner="true" api="read" """, """owner="true" api="read,write" """, StringComparison.Ordinal));

        ResultAssert.HasError(m.Analyze(), Codes.ApiRule);
    }

    [Fact]
    public void Owned_api_must_require_sign_in()
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace("""route="lists" />""", """route="lists" read="public" />""", StringComparison.Ordinal));

        ResultAssert.HasError(m.Analyze(), Codes.OwnerRule);
    }

    [Fact]
    public void Lookup_by_owner_is_an_error()
    {
        using var m = new TestModel(EfConfig).Domain(WithUnique(""" lookup="true" """));

        ResultAssert.HasError(m.Analyze(), Codes.OwnerRule);
    }

    [Fact]
    public void Child_without_owner_under_an_owned_parent_is_a_warning()
    {
        using var m = new TestModel(EfConfig).Domain(Body.Replace(
            """<Field id="4" name="owner_id" type="string(450)" owner="true" api="read" />""", "", StringComparison.Ordinal));

        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        ResultAssert.HasWarning(result, Codes.OwnerRule);
    }

    [Fact]
    public void Procedure_repository_passes_the_scope_owner_last()
    {
        var files = Generate(Body, ProcConfig);

        var repo = files["Infrastructure/Generated/TodoListRepository.g.cs"];
        Assert.Contains("internal sealed partial class TodoListRepository(IProcedureExecutor executor, TestDataSource source, IOwnerScope owners) : ITodoListRepository", repo);
        Assert.Contains("new ProcArgs { [\"list_id\"] = listId, [\"owner_id\"] = dataOwner.UserId }", repo);
        Assert.Contains("[\"owner_id\"] = currentUserId", repo);
        Assert.Contains("[\"owner_id\"] = dataOwner.UserId, [\"offset\"] = page.Skip", repo);

        // 기술자 순서 = SP 파라미터 순서 (MySQL 은 위치로 부른다): 소유자는 맨 뒤 (목록은 offset 앞)
        var procedures = files["Infrastructure/Generated/TestProcedures.g.cs"];
        var delete = procedures[procedures.IndexOf("uspTestDeleteTodoList", StringComparison.Ordinal)..];
        Assert.Matches("""new\("list_id".*\s+new\("owner_id".*\s+\]""", delete);
    }

    [Fact]
    public void Procedures_filter_by_owner_and_check_parents_in_every_engine()
    {
        var files = Generate(Body, ProcConfig);

        var get = files["db/sqlserver/uspTestGetTodoList.g.sql"];
        Assert.Contains("@OwnerId\tNVARCHAR(450)\t= NULL", get);
        Assert.Contains("(@OwnerId IS NULL OR [owner_id] = @OwnerId)", get);

        var insert = files["db/sqlserver/uspTestInsertTodoItem.g.sql"];
        Assert.Contains("IF @OwnerId IS NULL\n\t\t\tRETURN @ERROR_INVALID_PARAM;", insert);
        Assert.Contains("@ERROR_REFERENCE\t\tINT = 409", insert);
        Assert.Contains("AND NOT EXISTS (SELECT 1 FROM [dbo].[TodoList] AS p WHERE p.[list_id] = @ListId AND p.[owner_id] = @OwnerId)", insert);
        Assert.Contains("IF @OwnerId IS NOT NULL AND @ParentListId IS NOT NULL", insert);

        var pg = files.Single(f => f.Key.StartsWith("db/postgresql/", StringComparison.Ordinal) && f.Key.Contains("insert_todo_item", StringComparison.Ordinal)).Value;
        Assert.Contains("USING ERRCODE = 'TS409'", pg);
        Assert.Contains("p.owner_id = p_owner_id", pg);
        var pgList = files.Single(f => f.Key.StartsWith("db/postgresql/", StringComparison.Ordinal) && f.Key.Contains("list_todo_lists", StringComparison.Ordinal)).Value;
        Assert.Contains("(p_owner_id IS NULL OR t.owner_id = p_owner_id)", pgList);

        var my = files.Single(f => f.Key.StartsWith("db/mysql/", StringComparison.Ordinal) && f.Key.Contains("delete_todo_list", StringComparison.Ordinal)).Value;
        Assert.Matches("""IN p_list_id[^\n]*\n[^\n]*IN p_owner_id""", my);
        Assert.Contains("(p_owner_id IS NULL OR owner_id = p_owner_id)", my);
        var myInsert = files.Single(f => f.Key.StartsWith("db/mysql/", StringComparison.Ordinal) && f.Key.Contains("insert_todo_item", StringComparison.Ordinal)).Value;
        Assert.Contains("MYSQL_ERRNO = 50409", myInsert);
    }

    /// <summary>TodoList 에 (owner_id, name) 유니크를 더한다.</summary>
    private static string WithUnique(string attributes)
        => Body.Replace(
            """<Field id="3" name="name" type="string(100)" />""",
            """<Field id="3" name="name" type="string(100)" />""" + "\n" + $"""<Unique name="UX_TodoList_owner_name" fields="owner_id,name"{attributes}/>""",
            StringComparison.Ordinal);

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
