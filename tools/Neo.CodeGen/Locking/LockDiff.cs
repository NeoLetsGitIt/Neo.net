using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Locking;

public enum ChangeKind
{
    EntityAdded,
    EntityRenamed,
    EntityDropped,
    FieldAdded,
    FieldRenamed,
    FieldTypeChanged,
    FieldDropped,
}

/// <summary>잠금 파일 대비 변경 한 건. 생성기(단계 7)가 rename → .refactorlog 기록에 쓴다.</summary>
public sealed record LockChange(ChangeKind Kind, int EntityId, int? FieldId, string? OldName, string? NewName, string? OldType, string? NewType);

/// <summary>현재 모델과 model.lock.json 을 비교한다.</summary>
public static class LockDiff
{
    /// <param name="allowDrop">true 면 삭제를 경고로만 남긴다 (데이터가 사라지는 변경을 명시적으로 허용).</param>
    public static IReadOnlyList<LockChange> Compare(EntityModel model, ModelLock? lockFile, bool allowDrop, DiagnosticBag d)
    {
        var changes = new List<LockChange>();
        if (lockFile is null)
        {
            d.Info(Codes.EntityAdded, $"{ModelLock.FileName} 이 없습니다 — 모든 엔티티를 새로 추가하는 것으로 봅니다.", SourceLocation.None);
            changes.AddRange(model.Entities.Select(e => new LockChange(ChangeKind.EntityAdded, e.Id, null, null, e.Name, null, null)));
            return changes;
        }

        var locked = lockFile.Entities.ToDictionary(e => e.Id);
        var retiredEntities = lockFile.RetiredEntityIds.ToHashSet();

        foreach (var entity in model.Entities)
        {
            if (!locked.TryGetValue(entity.Id, out var old))
            {
                if (retiredEntities.Contains(entity.Id))
                {
                    d.Error(Codes.IdReused, $"엔티티 id {entity.Id} 는 예전에 삭제된 엔티티가 쓰던 번호라 다시 쓸 수 없습니다.", entity.Location);
                    continue;
                }
                d.Info(Codes.EntityAdded, $"엔티티 추가: {entity.Name} (id {entity.Id})", entity.Location);
                changes.Add(new LockChange(ChangeKind.EntityAdded, entity.Id, null, null, entity.Name, null, null));
                continue;
            }

            if (old.Name != entity.Name || old.Table != entity.TableName)
            {
                d.Warning(Codes.EntityRenamed,
                    $"엔티티 rename: {old.Name} → {entity.Name}" + (old.Table != entity.TableName ? $" (테이블 {old.Table} → {entity.TableName}, 데이터 보존 rename 으로 처리)" : ""),
                    entity.Location);
                changes.Add(new LockChange(ChangeKind.EntityRenamed, entity.Id, null, old.Table, entity.TableName, null, null));
            }

            CompareFields(entity, old, allowDrop, changes, d);
        }

        var currentIds = model.Entities.Select(e => e.Id).ToHashSet();
        foreach (var old in lockFile.Entities.Where(e => !currentIds.Contains(e.Id)))
        {
            Report(allowDrop, d, Codes.EntityDropped,
                $"엔티티 삭제: {old.Name} (id {old.Id}, 테이블 {old.Table}) — 테이블과 데이터가 사라집니다.");
            changes.Add(new LockChange(ChangeKind.EntityDropped, old.Id, null, old.Table, null, null, null));
        }

        return changes;
    }

    private static void CompareFields(EntityDef entity, LockedEntity old, bool allowDrop, List<LockChange> changes, DiagnosticBag d)
    {
        var lockedFields = old.Fields.ToDictionary(f => f.Id);
        var retired = old.RetiredFieldIds.ToHashSet();

        foreach (var field in entity.Fields)
        {
            if (!lockedFields.TryGetValue(field.Id, out var oldField))
            {
                if (retired.Contains(field.Id))
                {
                    d.Error(Codes.IdReused, $"'{entity.Name}' 의 필드 id {field.Id} 는 예전에 삭제된 필드가 쓰던 번호라 다시 쓸 수 없습니다.", field.Location);
                    continue;
                }
                d.Info(Codes.FieldAdded, $"필드 추가: {entity.Name}.{field.Name} (id {field.Id})", field.Location);
                changes.Add(new LockChange(ChangeKind.FieldAdded, entity.Id, field.Id, null, field.Name, null, field.Type.ToString()));
                continue;
            }

            if (oldField.Name != field.Name)
            {
                d.Warning(Codes.FieldRenamed, $"필드 rename: {entity.Name}.{oldField.Name} → {field.Name} (데이터 보존 rename 으로 처리)", field.Location);
                changes.Add(new LockChange(ChangeKind.FieldRenamed, entity.Id, field.Id, oldField.Name, field.Name, null, null));
            }

            var type = field.Type.ToString();
            if (oldField.Type != type)
            {
                d.Warning(Codes.FieldTypeChanged, $"필드 타입 변경: {entity.Name}.{field.Name} {oldField.Type} → {type} (데이터 변환 · 손실 가능성 확인)", field.Location);
                changes.Add(new LockChange(ChangeKind.FieldTypeChanged, entity.Id, field.Id, null, field.Name, oldField.Type, type));
            }
        }

        var currentIds = entity.Fields.Select(f => f.Id).ToHashSet();
        foreach (var dropped in old.Fields.Where(f => !currentIds.Contains(f.Id)))
        {
            Report(allowDrop, d, Codes.FieldDropped,
                $"필드 삭제: {entity.Name}.{dropped.Name} (id {dropped.Id}) — 컬럼과 데이터가 사라집니다.", entity.Location);
            changes.Add(new LockChange(ChangeKind.FieldDropped, entity.Id, dropped.Id, dropped.Name, null, dropped.Type, null));
        }
    }

    private static void Report(bool allowDrop, DiagnosticBag d, string code, string message, SourceLocation? location = null)
    {
        if (allowDrop)
            d.Warning(code, message + " (--allow-drop 로 허용됨)", location ?? SourceLocation.None);
        else
            d.Error(code, message + " 의도한 삭제라면 --allow-drop 을 붙이세요.", location ?? SourceLocation.None);
    }
}
