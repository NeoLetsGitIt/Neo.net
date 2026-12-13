using System.Text.Json;
using System.Text.Json.Serialization;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Locking;

/// <summary>
/// model.lock.json — 직전에 확정한 엔티티 · 필드 id ↔ 이름 · 타입 기록 (커밋한다).
/// id 가 같고 이름이 다르면 rename, 기록에 있던 id 가 없으면 삭제로 본다 (docs/ENTITY_CODEGEN.md §10.1).
/// 삭제한 id 는 retired 에 남겨 다시 쓰지 못하게 한다.
/// </summary>
public sealed record ModelLock(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("entities")] IReadOnlyList<LockedEntity> Entities,
    [property: JsonPropertyName("retiredEntityIds")] IReadOnlyList<int> RetiredEntityIds)
{
    public const string FileName = "model.lock.json";
    public const int CurrentVersion = 1;

    public static ModelLock? Load(string modelDirectory, DiagnosticBag diagnostics)
    {
        var path = Path.Combine(modelDirectory, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            var lockFile = JsonSerializer.Deserialize<ModelLock>(File.ReadAllText(path), JsonOptions);
            if (lockFile is null || lockFile.Version != CurrentVersion)
            {
                diagnostics.Error(Codes.LockInvalid, $"지원하지 않는 잠금 파일 버전입니다 (필요: {CurrentVersion}).", new SourceLocation(path, 0));
                return null;
            }
            return lockFile;
        }
        catch (JsonException ex)
        {
            diagnostics.Error(Codes.LockInvalid, $"잠금 파일을 읽을 수 없습니다: {ex.Message}", new SourceLocation(path, (int)(ex.LineNumber ?? -1) + 1));
            return null;
        }
    }

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions).ReplaceLineEndings("\n") + "\n";

    public void Save(string modelDirectory) => File.WriteAllText(Path.Combine(modelDirectory, FileName), Serialize());

    /// <summary>현재 모델로 새 잠금을 만든다. 이전 잠금의 retired id 와, 이번에 없어진 id 를 retired 로 넘긴다.</summary>
    public static ModelLock From(EntityModel model, ModelLock? previous)
    {
        var current = model.Entities.ToDictionary(e => e.Id);
        var previousById = previous?.Entities.ToDictionary(e => e.Id) ?? [];

        var entities = model.Entities
            .OrderBy(e => e.Id)
            .Select(e =>
            {
                var fieldIds = e.Fields.Select(f => f.Id).ToHashSet();
                var retired = previousById.TryGetValue(e.Id, out var old)
                    ? old.RetiredFieldIds.Concat(old.Fields.Select(f => f.Id).Where(id => !fieldIds.Contains(id)))
                    : [];
                return new LockedEntity(
                    e.Id,
                    e.Name,
                    e.TableName,
                    [.. e.Fields.OrderBy(f => f.Id).Select(f => new LockedField(f.Id, f.Name, f.Type.ToString()))],
                    [.. retired.Distinct().Order()]);
            })
            .ToList();

        var retiredEntities = (previous?.RetiredEntityIds ?? [])
            .Concat(previousById.Keys.Where(id => !current.ContainsKey(id)))
            .Distinct()
            .Order()
            .ToList();

        return new ModelLock(CurrentVersion, entities, retiredEntities);
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}

public sealed record LockedEntity(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("table")] string Table,
    [property: JsonPropertyName("fields")] IReadOnlyList<LockedField> Fields,
    [property: JsonPropertyName("retiredFieldIds")] IReadOnlyList<int> RetiredFieldIds);

public sealed record LockedField(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type);
