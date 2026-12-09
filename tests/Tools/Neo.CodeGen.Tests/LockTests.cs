using Neo.CodeGen.Locking;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>model.lock.json 비교: rename · 타입 변경 · 삭제 · id 재사용 (docs/ENTITY_CODEGEN.md §10.1).</summary>
public sealed class LockTests
{
    private static string Entity(string fields, string name = "Thing", int id = 1) => $"""
        <Entity id="{id}" name="{name}">
          <Field id="1" name="thing_id" type="int32" key="true" identity="true" />
          {fields}
        </Entity>
        """;

    [Fact]
    public void Unchanged_model_has_no_changes()
    {
        using var m = new TestModel().Domain(Entity("""<Field id="2" name="title" type="string(50)" />"""));
        m.Lock();

        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        Assert.Empty(result.Changes);
    }

    [Fact]
    public void Same_id_with_new_name_is_a_rename_not_a_drop()
    {
        using var m = new TestModel().Domain(Entity("""<Field id="2" name="title" type="string(50)" />"""));
        m.Lock();
        m.Domain(Entity("""<Field id="2" name="subject" type="string(50)" />"""));

        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        ResultAssert.HasWarning(result, Codes.FieldRenamed);
        var change = Assert.Single(result.Changes);
        Assert.Equal((ChangeKind.FieldRenamed, "title", "subject"), (change.Kind, change.OldName, change.NewName));
    }

    [Fact]
    public void Type_change_is_a_warning()
    {
        using var m = new TestModel().Domain(Entity("""<Field id="2" name="title" type="string(50)" />"""));
        m.Lock();
        m.Domain(Entity("""<Field id="2" name="title" type="string(80)" />"""));

        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        ResultAssert.HasWarning(result, Codes.FieldTypeChanged);
    }

    [Fact]
    public void Dropping_a_field_needs_allow_drop_and_retires_the_id()
    {
        using var m = new TestModel().Domain(Entity("""<Field id="2" name="title" type="string(50)" />"""));
        m.Lock();
        m.Domain(Entity(""));

        ResultAssert.HasError(m.Analyze(), Codes.FieldDropped);

        var allowed = m.Lock(allowDrop: true);
        ResultAssert.HasWarning(allowed, Codes.FieldDropped);

        var saved = ModelLock.Load(m.Directory, new DiagnosticBag())!;
        Assert.Equal([2], saved.Entities.Single().RetiredFieldIds);

        // 삭제된 id 를 다른 필드에 다시 쓰면 오류
        m.Domain(Entity("""<Field id="2" name="other" type="int32" />"""));
        ResultAssert.HasError(m.Analyze(), Codes.IdReused);
    }

    [Fact]
    public void Dropping_and_reusing_an_entity_id()
    {
        using var m = new TestModel().Domain(Entity("") + Entity("", name: "Other", id: 2));
        m.Lock();
        m.Domain(Entity(""));

        ResultAssert.HasError(m.Analyze(), Codes.EntityDropped);
        m.Lock(allowDrop: true);

        m.Domain(Entity("") + Entity("", name: "Again", id: 2));
        ResultAssert.HasError(m.Analyze(), Codes.IdReused);
    }

    [Fact]
    public void Entity_rename_is_detected_by_id()
    {
        using var m = new TestModel().Domain(Entity(""));
        m.Lock();
        m.Domain(Entity("", name: "Renamed"));

        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        ResultAssert.HasWarning(result, Codes.EntityRenamed);
        Assert.Equal(ChangeKind.EntityRenamed, Assert.Single(result.Changes).Kind);
    }

    [Fact]
    public void Corrupt_lock_file_is_an_error()
    {
        using var m = new TestModel().Domain(Entity(""));
        File.WriteAllText(Path.Combine(m.Directory, ModelLock.FileName), "{ not json");

        ResultAssert.HasError(m.Analyze(), Codes.LockInvalid);
    }
}
