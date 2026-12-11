using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>
/// tsClient 출력 (§11.7): 도메인마다 &lt;도메인&gt;Api.g.ts — enum · Dto · 요청 · options · 거르기 형식과 @neo/game-client 기반 &lt;엔티티&gt;Api.
/// C# client 출력과 같은 계약 (경로 · 쿼리 이름 · JSON 이름 · If-Match).
/// </summary>
public sealed class TsClientOutputTests
{
    private const string Config = """
        { "layout": "service", "data": "ef", "namespace": "Neo.Test", "root": ".",
          "outputs": {
            "contracts": "Contracts/Generated", "application": "Application/Generated",
            "infrastructure": "Infrastructure/Generated", "web": "Web/Generated", "tsClient": "ts/generated" } }
        """;

    private static (string? Ts, Dictionary<string, string> Files) Generate(string config = Config, string body = ClientOutputTests.Body)
    {
        using var m = new TestModel(config).Domain(body);
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        var d = new DiagnosticBag();
        new Generator(result).Run(check: false, d);
        Assert.False(d.HasErrors, string.Join(Environment.NewLine, d.Items));

        var files = Directory.GetFiles(m.Directory, "*.g.*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(m.Directory, p).Replace('\\', '/'), File.ReadAllBytes);
        var ts = files.Keys.FirstOrDefault(k => k.EndsWith(".g.ts", StringComparison.Ordinal));
        if (ts is not null)
        {
            var bytes = files[ts];
            Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..], "TS 파일은 BOM 없이");
        }
        return (ts is null ? null : System.Text.Encoding.UTF8.GetString(files[ts]).Replace("\r\n", "\n", StringComparison.Ordinal),
            files.ToDictionary(f => f.Key, f => System.Text.Encoding.UTF8.GetString(f.Value)));
    }

    [Fact]
    public void One_file_per_domain_with_types_and_api_classes_only_for_api_entities()
    {
        var (ts, files) = Generate();

        Assert.Single(files.Keys, k => k.StartsWith("ts/generated/", StringComparison.Ordinal));
        Assert.Contains("ts/generated/TestApi.g.ts", files.Keys);
        Assert.Contains("export class TodoListApi {", ts);
        Assert.Contains("export class TodoItemApi {", ts);
        Assert.Contains("export class ItemTagApi {", ts);
        Assert.DoesNotContain("AuditRow", ts);                       // <Api> 없는 엔티티
        Assert.Contains("import type { ApiPage, ApiResult, NeoClient, RequestOptions } from \"@neo/game-client\";", ts);
        Assert.Contains("export function createTestApi(client: NeoClient) {", ts);
        Assert.Contains("    todoItems: new TodoItemApi(client),", ts);
    }

    [Fact]
    public void Without_a_ts_client_output_nothing_is_written()
    {
        var (ts, _) = Generate(Config.Replace(", \"tsClient\": \"ts/generated\"", "", StringComparison.Ordinal));
        Assert.Null(ts);
    }

    [Fact]
    public void Enums_are_const_objects_and_json_types_follow_the_server()
    {
        var (ts, _) = Generate();

        Assert.Contains("export const Priority = {\n  Low: 0,\n  High: 1,\n} as const;\nexport type Priority = (typeof Priority)[keyof typeof Priority];", ts);
        Assert.Contains("export interface TodoItemDto {\n  itemId: number;\n  listId: number;\n  title: string;\n  priority: Priority;\n  dueTime: string | null;\n}", ts);
        Assert.Contains("export interface SaveTodoItemRequest {", ts);
        Assert.Contains("  dueTime?: string | null;", ts);                 // nullable → 빼도 된다
        Assert.Contains("  title: string;", ts);
        Assert.Contains("export function toSaveTodoItemRequest(dto: TodoItemDto): SaveTodoItemRequest {", ts);
        Assert.Contains("export interface TodoListOption {\n  listId: number;\n  name: string;\n}", ts);
    }

    [Fact]
    public void List_sends_search_filters_and_paging_with_the_csharp_query_names()
    {
        var (ts, _) = Generate();

        Assert.Contains("export interface TodoItemFilter {", ts);
        Assert.Contains("  listId?: number | null;", ts);
        Assert.Contains("  priority?: readonly Priority[] | null;", ts);
        Assert.Contains("  dueTimeFrom?: Date | string | null;", ts);
        Assert.Contains("  dueTimeIsNull?: boolean | null;", ts);
        Assert.Contains("params: TodoItemFilter & { q?: string | null; page?: number; size?: number } = {},", ts);
        Assert.Contains("""
                const query = new NeoQuery()
                  .add("q", params.q)
                  .add("listId", params.listId)
                  .addEach("priority", params.priority)
                  .add("dueTimeFrom", params.dueTimeFrom)
                  .add("dueTimeTo", params.dueTimeTo)
                  .add("dueTimeIsNull", params.dueTimeIsNull)
                  .add("page", params.page)
                  .add("size", params.size);
                return this.client.get<ApiPage<TodoItemDto>>(query.appendTo(todoItemsRoute), options);
            """.Replace("\r\n", "\n", StringComparison.Ordinal), ts);
        Assert.Contains("export const todoItemsRoute = \"api/test/items\";", ts);
        Assert.Contains("listOptions(options?: RequestOptions): Promise<ApiResult<TodoListOption[]>> {", ts);
    }

    [Fact]
    public void Writes_send_if_match_only_for_row_versioned_entities()
    {
        var (ts, _) = Generate();

        Assert.Contains("update(listId: number, request: SaveTodoListRequest, rowVersion?: number | null, options?: RequestOptions): Promise<ApiResult<TodoListDto>> {", ts);
        Assert.Contains("필수 (없으면 428)", ts);
        Assert.Contains("return this.client.put<TodoListDto>(`${todoListsRoute}/${listId}`, request, withIfMatch(options, rowVersion));", ts);
        Assert.Contains("delete(itemId: number, options?: RequestOptions): Promise<ApiResult> {", ts);   // rowversion 없음
        Assert.Contains("return this.client.delete(`${todoItemsRoute}/${itemId}`, options);", ts);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(ts!, "function withIfMatch"));
    }

    [Fact]
    public void Readonly_api_and_composite_string_keys_are_url_encoded()
    {
        var (generated, _) = Generate();
        var ts = Assert.IsType<string>(generated);
        var itemTag = ts[ts.IndexOf("export class ItemTagApi", StringComparison.Ordinal)..];
        itemTag = itemTag[..itemTag.IndexOf("\n}\n", StringComparison.Ordinal)];

        Assert.Contains("get(itemId: number, tag: string, options?: RequestOptions): Promise<ApiResult<ItemTagDto>> {", itemTag);
        Assert.Contains("`${itemTagsRoute}/${itemId}/${encodeURIComponent(tag)}`", itemTag);
        Assert.DoesNotContain("create(", itemTag);
        Assert.DoesNotContain("update(", itemTag);
        Assert.DoesNotContain("delete(", itemTag);
        Assert.DoesNotContain("interface SaveItemTagRequest", ts);
    }

    [Fact]
    public void Check_mode_reports_a_stale_ts_file()
    {
        using var m = new TestModel(Config).Domain(ClientOutputTests.Body);
        var result = m.Analyze();
        var d = new DiagnosticBag();
        new Generator(result).Run(check: false, d);
        var path = Directory.GetFiles(m.Directory, "*.g.ts", SearchOption.AllDirectories).Single();
        File.AppendAllText(path, "// 손으로 고침\n");

        var changes = new Generator(result).Run(check: true, new DiagnosticBag());
        Assert.Contains(changes, c => string.Equals(Path.GetFullPath(c.FullPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) && c.Kind == FileChangeKind.Changed);
    }
}
