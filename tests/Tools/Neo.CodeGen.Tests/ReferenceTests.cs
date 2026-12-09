using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>외래 키 &lt;Reference&gt; (docs/ENTITY_CODEGEN.md §3.3): 검사(NEO2023) · 자동 인덱스 · 4개 엔진 SQL · EF 구성 · SQL Server CATCH.</summary>
public sealed class ReferenceTests
{
    private const string Folder = """
        <Entity id="1" name="Folder" plural="Folders">
          <Field id="1" name="folder_id" type="int32" key="true" identity="true" />
          <Field id="2" name="name" type="string(50)" />
          <Procedures><Crud ops="Get,Insert,Delete" /></Procedures>
        </Entity>
        <Entity id="3" name="Tag" plural="Tags">
          <Field id="1" name="tag_id" type="int32" key="true" identity="true" />
          <Procedures><Crud ops="Get,Delete" /></Procedures>
        </Entity>
        """;

    private static string Note(string references, string fields = "", string indexes = "") => $"""
        <Entity id="2" name="Note" plural="Notes">
          <Field id="1" name="note_id" type="int32" key="true" identity="true" />
          <Field id="2" name="folder_id" type="int32" />
          <Field id="3" name="parent_id" type="int32" nullable="true" />
          <Field id="4" name="title" type="string(50)" />
          {fields}
          {references}
          {indexes}
          <Procedures><Crud ops="Get,Insert,Delete" /></Procedures>
        </Entity>
        """;

    private const string Valid = """
        <Reference name="FK_Note_Folder" fields="folder_id" entity="Folder" onDelete="cascade" />
        <Reference name="FK_Note_Parent" fields="parent_id" entity="Note" />
        """;

    private const string AllOutputs = """
        { "layout": "package", "namespace": "Test", "root": ".",
          "outputs": { "sqlserver": "ss", "postgresql": "pg", "mysql": "my", "mariadb": "ma", "contracts": "c", "core": "core", "web": "web" } }
        """;

    private const string EfOutputs = """
        { "layout": "service", "data": "ef", "namespace": "Neo.Test", "root": ".",
          "outputs": { "contracts": "c", "application": "a", "infrastructure": "i", "web": "w" } }
        """;

    private static Dictionary<string, string> Generate(string config, string body)
    {
        using var m = new TestModel(config).Domain(body);
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        var d = new DiagnosticBag();
        new Generator(result).Run(check: false, d);
        Assert.False(d.HasErrors, string.Join(Environment.NewLine, d.Items));
        return Directory.GetFiles(m.Directory, "*.g.*", SearchOption.AllDirectories).ToDictionary(
            p => Path.GetRelativePath(m.Directory, p).Replace('\\', '/'),
            p => File.ReadAllText(p).Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Sql_server_gets_one_file_per_foreign_key()
    {
        var files = Generate(AllOutputs, Folder + Note(Valid));

        var fk = files["ss/FK_Note_Folder.g.sql"];
        Assert.Contains("ALTER TABLE [dbo].[Note]", fk);
        Assert.Contains("ADD CONSTRAINT [FK_Note_Folder] FOREIGN KEY ([folder_id])", fk);
        Assert.Contains("REFERENCES [dbo].[Folder] ([folder_id])", fk);
        Assert.Contains("ON DELETE CASCADE", fk);
        Assert.Contains("ON DELETE NO ACTION", files["ss/FK_Note_Parent.g.sql"]);   // restrict = NO ACTION (SQL Server 에 RESTRICT 없음)
    }

    [Fact]
    public void Snake_engines_put_foreign_keys_in_a_file_sorted_after_the_tables()
    {
        var files = Generate(AllOutputs, Folder + Note(Valid));

        foreach (var engine in new[] { "pg", "my", "ma" })
        {
            var fk = files[$"{engine}/schema/zz_test_foreign_keys.g.sql"];
            Assert.Contains("ALTER TABLE note\n  ADD CONSTRAINT fk_note_folder FOREIGN KEY (folder_id)\n  REFERENCES folder (folder_id) ON DELETE CASCADE;", fk);
            Assert.Contains("REFERENCES note (note_id) ON DELETE RESTRICT;", fk);
            Assert.DoesNotContain("FOREIGN KEY", files[$"{engine}/schema/note.g.sql"]);
        }
    }

    [Fact]
    public void Foreign_key_columns_get_an_index_unless_one_already_leads_with_them()
    {
        var files = Generate(AllOutputs, Folder + Note(Valid, indexes: """<Index name="IX_Note_parent_title" fields="parent_id,title" />"""));

        var table = files["ss/Note.g.sql"];
        Assert.Contains("CREATE NONCLUSTERED INDEX [IX_Note_folder_id]", table);
        Assert.DoesNotContain("IX_Note_parent_id", table);   // IX_Note_parent_title 이 parent_id 로 시작한다
        Assert.Contains("CREATE INDEX ix_note_folder_id", files["pg/schema/note.g.sql"]);
        Assert.Contains("INDEX ix_note_folder_id (folder_id)", files["my/schema/note.g.sql"]);
    }

    [Fact]
    public void Sql_server_procedures_rethrow_foreign_key_violations_only_where_references_apply()
    {
        var files = Generate(AllOutputs, Folder + Note(Valid));
        const string Rethrow = "(ERROR_NUMBER() = 547 AND (ERROR_MESSAGE() LIKE N'%FOREIGN KEY%' OR ERROR_MESSAGE() LIKE N'%REFERENCE%'))";

        Assert.Contains(Rethrow, files["ss/uspTestInsertNote.g.sql"]);    // 참조하는 쪽
        Assert.Contains(Rethrow, files["ss/uspTestDeleteFolder.g.sql"]);  // 참조되는 쪽
        Assert.DoesNotContain("547", files["ss/uspTestDeleteTag.g.sql"]); // 관계없는 엔티티는 그대로
    }

    [Fact]
    public void Ef_configuration_maps_foreign_keys_without_navigations()
    {
        var files = Generate(EfOutputs, Folder + Note(Valid));
        var note = files["i/NoteEntity.g.cs"];

        Assert.Contains("b.HasOne<FolderEntity>().WithMany().HasForeignKey(x => x.FolderId)", note);
        Assert.Contains(".HasConstraintName(\"FK_Note_Folder\").OnDelete(DeleteBehavior.Cascade);", note);
        Assert.Contains(".HasConstraintName(\"FK_Note_Parent\").OnDelete(DeleteBehavior.Restrict);", note);
        Assert.Contains("b.HasIndex(x => x.FolderId).HasDatabaseName(\"IX_Note_folder_id\")", note);
        Assert.DoesNotContain("public FolderEntity", note);   // 탐색 속성 없음 — Dto 와 같은 평평한 엔티티
    }

    [Theory]
    [InlineData("""<Reference name="FK_Note_X" fields="folder_id" entity="Missing" />""", "'Missing'")]
    [InlineData("""<Reference name="FK_Note_X" fields="folder_id,parent_id" entity="Folder" />""", "키는 1개")]
    [InlineData("""<Reference name="FK_Note_X" fields="title" entity="Folder" />""", "타입이 다릅니다")]
    [InlineData("""<Reference name="FK_Note_X" fields="folder_id" entity="Folder" onDelete="setNull" />""", "nullable")]
    [InlineData("""<Reference name="FK_Note_X" fields="parent_id" entity="Note" onDelete="cascade" />""", "자기 참조")]
    public void Invalid_references_are_errors(string reference, string mentioned)
    {
        using var m = new TestModel().Domain(Folder + Note(reference));

        var result = m.Analyze();
        ResultAssert.HasError(result, Codes.ReferenceRule);
        Assert.Contains(result.Diagnostics.Items, x => x.Code == Codes.ReferenceRule && x.Message.Contains(mentioned, StringComparison.Ordinal));
    }

    [Fact]
    public void Unknown_field_and_duplicate_constraint_names_are_errors()
    {
        using var unknown = new TestModel().Domain(Folder + Note("""<Reference name="FK_Note_X" fields="nope" entity="Folder" />"""));
        ResultAssert.HasError(unknown.Analyze(), Codes.UnknownField);

        using var duplicate = new TestModel().Domain(Folder + Note("""
            <Reference name="FK_Note_Folder" fields="folder_id" entity="Folder" />
            <Reference name="FK_Note_Folder" fields="parent_id" entity="Note" />
            """));
        ResultAssert.HasError(duplicate.Analyze(), Codes.DuplicateDbObject);
    }

    [Fact]
    public void Two_cascade_paths_to_one_table_are_an_error()
    {
        // Folder 를 지울 때 Note 로 가는 cascade 가 두 길 (folder_id, other_folder_id) — SQL Server 가 거부한다
        using var m = new TestModel().Domain(Folder + Note(
            """
            <Reference name="FK_Note_Folder" fields="folder_id" entity="Folder" onDelete="cascade" />
            <Reference name="FK_Note_Folder2" fields="other_folder_id" entity="Folder" onDelete="cascade" />
            """,
            fields: """<Field id="5" name="other_folder_id" type="int32" />"""));

        var result = m.Analyze();
        ResultAssert.HasError(result, Codes.ReferenceRule);
        Assert.Contains(result.Diagnostics.Items, x => x.Message.Contains("1785", StringComparison.Ordinal));
    }

    [Fact]
    public void References_across_domains_are_errors()
    {
        using var m = new TestModel()
            .Domain(Folder, name: "Library", prefix: "LB", file: "Library.entity.xml")
            .Domain(Note("""<Reference name="FK_Note_Folder" fields="folder_id" entity="Folder" />"""), name: "Notes", prefix: "NT", file: "Notes.entity.xml");

        var result = m.Analyze();
        Assert.Contains(result.Diagnostics.Items, x => x.Code == Codes.ReferenceRule && x.Message.Contains("다른 도메인", StringComparison.Ordinal));
    }
}
