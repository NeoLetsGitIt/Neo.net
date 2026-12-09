using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>"data": "ef" (docs/ENTITY_CODEGEN.md §11.5): 설정 검사 · 쓸 수 없는 정의(NEO2022) · 엔티티/구성/EF 저장소 생성.</summary>
public sealed class EfModeTests
{
    private const string Config = """
        { "layout": "service", "data": "ef", "namespace": "Neo.Test", "root": ".",
          "outputs": {
            "contracts": "Contracts/Generated", "application": "Application/Generated",
            "infrastructure": "Infrastructure/Generated", "web": "Web/Generated" } }
        """;

    private const string Body = """
        <Entity id="1" name="TestItem" plural="TestItems" description="시험 항목">
          <Field id="1" name="item_id" type="int32" key="true" identity="true" />
          <Field id="2" name="title" type="string(50)" />
          <Field id="3" name="body" type="string(500)" nullable="true" />
          <Field id="4" name="created_at" type="datetime" default="now" />
          <Field id="5" name="row_version" type="rowversion" />
          <Unique name="UX_TestItem_title" fields="title" />
          <Index name="IX_TestItem_created" fields="created_at desc" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
            <List search="title" sort="created_at desc" />
          </Procedures>
          <Api mode="crud" route="items" />
        </Entity>
        """;

    private static Dictionary<string, string> Generate(string body = Body)
    {
        using var m = new TestModel(Config).Domain(body);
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
    public void Empty_domain_still_generates_the_registration_methods_the_service_calls()
    {
        // new-service.ps1 -Model -NoSample: 엔티티가 없어도 손코드가 부르는 Add<도메인>Generated* 가 있어야 빌드된다
        var files = Generate("");

        Assert.Equal(
            ["Application/Generated/TestGeneratedServices.g.cs", "Infrastructure/Generated/TestGeneratedServices.g.cs"],
            files.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("AddTestGeneratedApplication(this IServiceCollection services)", files["Application/Generated/TestGeneratedServices.g.cs"]);
        Assert.Contains("AddTestGeneratedInfrastructure(this IServiceCollection services)", files["Infrastructure/Generated/TestGeneratedServices.g.cs"]);
    }

    [Fact]
    public void Generates_entity_and_ef_repository_without_procedures_or_sql()
    {
        var files = Generate();

        Assert.Equal(
            [
                "Application/Generated/ITestItemRepository.g.cs",
                "Application/Generated/TestGeneratedServices.g.cs",
                "Application/Generated/TestItemService.g.cs",
                "Contracts/Generated/SaveTestItemRequest.g.cs",
                "Contracts/Generated/TestItemDto.g.cs",
                "Contracts/Generated/TestRoutes.g.cs",
                "Infrastructure/Generated/TestGeneratedServices.g.cs",
                "Infrastructure/Generated/TestItemEntity.g.cs",
                "Infrastructure/Generated/TestItemRepository.g.cs",
                "Web/Generated/TestItemApi.g.cs",
            ],
            files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Entity_configuration_maps_the_xml_definition()
    {
        var entity = Generate()["Infrastructure/Generated/TestItemEntity.g.cs"];

        Assert.Contains("namespace Neo.Test.Infrastructure;", entity);
        Assert.Contains("public sealed partial class TestItemEntity", entity);
        Assert.Contains("IEntityTypeConfiguration<TestItemEntity>", entity);
        Assert.Contains("b.ToTable(\"TestItem\", t => t.HasComment(\"시험 항목\"));", entity);
        Assert.Contains(".ValueGeneratedOnAdd()", entity);              // identity
        Assert.Contains(".HasMaxLength(50)", entity);
        Assert.Contains(".IsConcurrencyToken()", entity);               // rowversion → BIGINT 동시성 토큰
        Assert.Contains(".IsUnique().HasDatabaseName(\"UX_TestItem_title\")", entity);
        Assert.Contains(".HasDatabaseName(\"IX_TestItem_created\")", entity);
        Assert.Contains("IsDescending", entity);
        Assert.Contains("HasColumnName(\"item_id\")", entity);
    }

    [Fact]
    public void Entity_configuration_ends_with_a_hand_code_hook()
    {
        var entity = Generate()["Infrastructure/Generated/TestItemEntity.g.cs"];

        Assert.Contains("internal sealed partial class TestItemEntityConfiguration : IEntityTypeConfiguration<TestItemEntity>", entity);
        Assert.Contains("partial void ConfigureCustom(EntityTypeBuilder<TestItemEntity> b);", entity);
        // 생성 매핑을 모두 끝낸 뒤에 불러야 손코드가 덮어쓸 수 있다
        Assert.True(entity.IndexOf("ConfigureCustom(b);", StringComparison.Ordinal) > entity.LastIndexOf("b.HasIndex(", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""<Field id="9" name="total" type="int32"><Computed>1 + 1</Computed></Field>""")]
    [InlineData("""<Check name="CK_TestItem_title"><Expression>title &lt;&gt; ''</Expression></Check>""", "<Procedures>")]
    public void Unsupported_definitions_point_to_the_hook(string extra, string before = "<Unique ")
    {
        using var m = new TestModel(Config).Domain(Body.Replace(before, extra + "\n      " + before, StringComparison.Ordinal));

        Assert.Contains(m.Analyze().Diagnostics.Items, x => x.Code == Codes.EfUnsupported && x.Message.Contains("ConfigureCustom", StringComparison.Ordinal));
    }

    [Fact]
    public void Repository_uses_dbcontext_and_checks_versions()
    {
        var files = Generate();
        var repo = files["Infrastructure/Generated/TestItemRepository.g.cs"];

        Assert.Contains("internal sealed partial class TestItemRepository(DbContext db) : ITestItemRepository", repo);
        Assert.Contains("UseTransactionAsync(transaction, cancellationToken)", repo);
        Assert.Contains("AsNoTracking()", repo);
        Assert.Contains(".ToLower().Contains(term)", repo);              // 대소문자 무시 검색
        Assert.Contains("TrySaveChangesAsync(cancellationToken)", repo);  // 유니크 위반 → 409, 동시성 → 412
        Assert.Contains("Error.VersionMismatch()", repo);
        Assert.DoesNotContain("TestProcedures", repo);

        Assert.Contains("ITestItemRepository, TestItemRepository", files["Infrastructure/Generated/TestGeneratedServices.g.cs"]);
        Assert.DoesNotContain("DbTransaction", files["Contracts/Generated/TestItemDto.g.cs"]);
    }

    [Theory]
    [InlineData("""{ "layout": "package", "data": "ef", "namespace": "Neo.Test", "root": ".", "outputs": { "core": "x" } }""", "layout")]
    [InlineData("""{ "layout": "service", "data": "ef", "namespace": "Neo.Test", "root": ".", "outputs": { "infrastructure": "x", "sqlserver": "db" } }""", "'sqlserver'")]
    [InlineData("""{ "layout": "service", "data": "dapper", "namespace": "Neo.Test", "root": ".", "outputs": { "infrastructure": "x" } }""", "data")]
    public void Config_rejects_invalid_ef_settings(string config, string mentioned)
    {
        using var m = new TestModel(config).Domain(Body);

        var result = m.Analyze();
        ResultAssert.HasError(result, Codes.ConfigInvalid);
        Assert.Contains(result.Diagnostics.Items, x => x.Code == Codes.ConfigInvalid && x.Message.Contains(mentioned, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""<Field id="9" name="total" type="int32"><Computed>1 + 1</Computed></Field>""")]
    [InlineData("""<Field id="9" name="memo" type="string(50)"><DbType engine="mysql">VARCHAR(50)</DbType></Field>""")]
    [InlineData("""<Field id="9" name="code" type="string(50)" collation="binary" />""")]
    [InlineData("""<Field id="9" name="who" type="string(128)" default="current_user" />""")]
    [InlineData("""<Field id="9" name="host" type="string(128)" default="client_host" />""")]
    [InlineData("""<Check name="CK_TestItem_title"><Expression>title &lt;&gt; ''</Expression></Check>""", "<Procedures>")]
    public void Engine_specific_definitions_are_errors(string extra, string before = "<Unique ")
    {
        using var m = new TestModel(Config).Domain(Body.Replace(before, extra + "\n      " + before, StringComparison.Ordinal));

        ResultAssert.HasError(m.Analyze(), Codes.EfUnsupported);
    }

    [Fact]
    public void Index_include_columns_are_a_warning()
    {
        using var m = new TestModel(Config).Domain(Body.Replace("fields=\"created_at desc\"", "fields=\"created_at desc\" include=\"title\"", StringComparison.Ordinal));

        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        ResultAssert.HasWarning(result, Codes.EfUnsupported);
    }

    [Fact]
    public void Hand_written_procs_are_errors()
    {
        using var m = new TestModel(Config).Domain(Body + """

            <Proc ref="uspTestPing" name="Ping" />
            """);

        ResultAssert.HasError(m.Analyze(), Codes.EfUnsupported);
    }
}
