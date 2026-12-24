using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Neo.CodeGen.Protocol;

/// <summary>
/// 월드 패킷 스키마 (model/world/protocol.json) — docs/MMORPG_SERVER_DESIGN.md §5.2.
/// 구조체 · 메시지의 필드 순서가 곧 바이트 순서다 (JSON 객체에 적은 순서).
/// </summary>
internal sealed record ProtocolSchema(
    string CSharpNamespace,
    string? CSharpOutput,
    string? TypeScriptOutput,
    IReadOnlyList<ProtocolType> Structs,
    IReadOnlyList<ProtocolType> Messages,
    IReadOnlyList<ProtocolConstants> Constants,
    ProtocolClient? Client = null)
{
    /// <summary>스키마 해시 (FNV-1a 32): 이름 · ID · 방향 · 필드 이름 · 타입이 같으면 같다. 입장 때 서버 · 클라이언트 호환 확인에 쓴다.
    /// 상수(<see cref="Constants"/>)는 넣지 않는다 — 결과 코드를 더해도 옛 클라이언트가 들어올 수 있다.</summary>
    public uint Hash
    {
        get
        {
            var canonical = new StringBuilder();
            foreach (var type in Structs.Concat(Messages))
            {
                canonical.Append(type.IsStruct ? "struct " : "message ").Append(type.Name)
                    .Append(':').Append(type.Id.ToString(CultureInfo.InvariantCulture)).Append(':').Append(type.Direction).Append('{');
                foreach (var f in type.Fields)
                {
                    canonical.Append(f.Name).Append(':').Append(f.Type.Text).Append(f.Optional ? "?" : "").Append(';');
                }

                canonical.Append('}');
            }

            var hash = 2166136261u;
            foreach (var b in Encoding.UTF8.GetBytes(canonical.ToString()))
            {
                hash = (hash ^ b) * 16777619u;
            }

            return hash;
        }
    }
}

/// <summary>상수 표 (결과 코드 · 종류 …). 값은 모두 u8 이거나 모두 string.</summary>
/// <param name="ClientCSharp">C# 클라이언트에도 만든다 (<c>clientCSharp: false</c> 면 SDK 가 손으로 쓴 형식이 있다 — 그 값도 프로토콜의 상수를 가리킨다).</param>
internal sealed record ProtocolConstants(string Name, string ClientName, string? Doc, bool IsString, bool ClientCSharp, IReadOnlyList<ProtocolConstant> Values);

/// <param name="Literal">C# · TS 에 그대로 쓰는 리터럴 (숫자 또는 따옴표 친 문자열).</param>
internal sealed record ProtocolConstant(string Name, string Literal, string? Doc);

/// <summary>클라이언트 SDK 에 자기 이름으로 만드는 상수 (<c>client</c>).</summary>
internal sealed record ProtocolClient(string CSharpNamespace, string? CSharpOutput, string? TypeScriptOutput, string TypeScriptFrom);

/// <summary>메시지(ID 있음) 또는 구조체(ID 0).</summary>
internal sealed record ProtocolType(string Name, bool IsStruct, ushort Id, string Direction, string? Doc, IReadOnlyList<ProtocolField> Fields)
{
    /// <summary>선택 필드 (존재 마스크 u8 의 비트 순서). 마스크는 첫 선택 필드 바로 앞에 쓴다.</summary>
    public IReadOnlyList<ProtocolField> OptionalFields => Fields.Where(f => f.Optional).ToList();

    public bool HasOptional => Fields.Any(f => f.Optional);
}

internal sealed record ProtocolField(string Name, FieldType Type, string? Doc, bool Optional = false);

/// <summary>필드 타입: 기본 타입 · 구조체 이름 · list&lt;T&gt;.</summary>
internal sealed record FieldType(string Text, string? Primitive, string? Struct, FieldType? Element)
{
    public bool IsList => Element is not null;
}

internal sealed class ProtocolSchemaException(IReadOnlyList<string> errors)
    : Exception("프로토콜 스키마 오류:\n  " + string.Join("\n  ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

internal static partial class ProtocolSchemaLoader
{
    /// <summary>지원하는 기본 타입.</summary>
    public static readonly IReadOnlySet<string> Primitives = new HashSet<string>(StringComparer.Ordinal)
    {
        "u8", "bool", "u16", "q16", "u32", "i32", "varint", "string",
    };

    private static readonly string[] Directions = ["c2s", "s2c", "both"];

    /// <summary>생성된 C# 멤버와 겹치는 이름 (PascalCase 로 바꾸면 겹친다).</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "messageId", "typeId", "getSize", "write", "read" };

    public static ProtocolSchema LoadFile(string path, out string baseDirectory)
    {
        baseDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return Parse(File.ReadAllText(path));
    }

    public static ProtocolSchema Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        var errors = new List<string>();

        string? csNamespace = null, csOutput = null, tsOutput = null;
        if (root.TryGetProperty("csharp", out var cs))
        {
            csNamespace = GetString(cs, "namespace");
            csOutput = GetString(cs, "output");
        }

        if (root.TryGetProperty("typescript", out var ts))
        {
            tsOutput = GetString(ts, "output");
        }

        string prefix = "";
        ProtocolClient? client = null;
        if (root.TryGetProperty("client", out var c))
        {
            prefix = GetString(c, "prefix") ?? "";
            var (clientCs, clientTs) = (c.TryGetProperty("csharp", out var x) ? x : default, c.TryGetProperty("typescript", out var y) ? y : default);
            client = new ProtocolClient(GetString(clientCs, "namespace") ?? "Neo.Client.World", GetString(clientCs, "output"), GetString(clientTs, "output"), GetString(clientTs, "from") ?? "@neo/world-protocol");
        }

        csNamespace ??= "Neo.World.Protocol";
        if (!NamespacePattern().IsMatch(csNamespace))
        {
            errors.Add($"csharp.namespace '{csNamespace}' 이 올바른 네임스페이스가 아닙니다.");
        }

        var rawStructs = ReadTypes(root, "structs", isStruct: true, errors);
        var rawMessages = ReadTypes(root, "messages", isStruct: false, errors);
        var structNames = rawStructs.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in rawStructs.Concat(rawMessages))
        {
            if (!names.Add(type.Name))
            {
                errors.Add($"이름 '{type.Name}' 이 두 번 정의되었습니다.");
            }
        }

        var constants = ReadConstants(root, prefix, errors);
        foreach (var name in constants.Select(t => t.Name).Where(n => !names.Add(n)))
        {
            errors.Add($"이름 '{name}' 이 두 번 정의되었습니다.");
        }

        foreach (var group in constants.GroupBy(t => t.ClientName).Where(g => g.Count() > 1))
        {
            errors.Add($"클라이언트 이름 '{group.Key}' 이 겹칩니다: {string.Join(", ", group.Select(t => t.Name))}.");
        }

        foreach (var group in rawMessages.GroupBy(m => m.Id).Where(g => g.Count() > 1))
        {
            errors.Add($"메시지 ID 0x{group.Key:X4} 이 겹칩니다: {string.Join(", ", group.Select(m => m.Name))}.");
        }

        ProtocolType Resolve(RawType raw)
        {
            var fields = new List<ProtocolField>();
            var fieldNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, typeText, doc, optional) in raw.Fields)
            {
                var where = $"{raw.Name}.{name}";
                if (!IdentifierPattern().IsMatch(name))
                {
                    errors.Add($"{where}: 필드 이름은 camelCase 식별자여야 합니다.");
                }

                if (Reserved.Contains(name))
                {
                    errors.Add($"{where}: '{name}' 은 생성 코드가 쓰는 이름이라 필드 이름으로 쓸 수 없습니다.");
                }

                if (!fieldNames.Add(name))
                {
                    errors.Add($"{where}: 필드 이름이 겹칩니다.");
                }

                var type = ParseType(typeText, structNames, where, errors);
                if (type is not null && raw.IsStruct && type.IsList)
                {
                    errors.Add($"{where}: 구조체에는 list 필드를 둘 수 없습니다 (구조체는 값 타입이라 목록을 재사용할 수 없다 — 메시지에 두세요).");
                }

                if (type is not null && optional && type.IsList)
                {
                    errors.Add($"{where}: list 는 선택 필드가 될 수 없습니다 (빈 목록을 쓰세요).");
                }

                if (type is not null)
                {
                    fields.Add(new ProtocolField(name, type, doc, optional));
                }
            }

            if (fields.Count(f => f.Optional) > 8)
            {
                errors.Add($"{raw.Name}: 선택 필드는 8개까지입니다 (존재 마스크 u8).");
            }

            return new ProtocolType(raw.Name, raw.IsStruct, raw.Id, raw.Direction, raw.Doc, fields);
        }

        var structs = rawStructs.Select(Resolve).ToList();
        var messages = rawMessages.Select(Resolve).ToList();

        // 구조체가 자기 자신을 (간접으로) 품으면 무한 크기
        var byName = structs.ToDictionary(s => s.Name, StringComparer.Ordinal);
        foreach (var s in structs)
        {
            if (ContainsCycle(s.Name, s, byName, []))
            {
                errors.Add($"구조체 '{s.Name}' 가 자기 자신을 품습니다.");
            }
        }

        if (errors.Count > 0)
        {
            throw new ProtocolSchemaException(errors);
        }

        return new ProtocolSchema(csNamespace, csOutput, tsOutput, structs, messages, constants, client);
    }

    private static List<ProtocolConstants> ReadConstants(JsonElement root, string prefix, List<string> errors)
    {
        var result = new List<ProtocolConstants>();
        if (!root.TryGetProperty("constants", out var section))
        {
            return result;
        }

        foreach (var table in section.EnumerateObject())
        {
            var where = $"constants.{table.Name}";
            var clientName = GetString(table.Value, "client") ?? prefix + table.Name;
            if (!TypeNamePattern().IsMatch(table.Name) || !TypeNamePattern().IsMatch(clientName))
            {
                errors.Add($"{where}: 이름은 PascalCase 식별자여야 합니다.");
            }

            var type = GetString(table.Value, "type") ?? "u8";
            if (type is not ("u8" or "string"))
            {
                errors.Add($"{where}: type 은 u8 · string 중 하나여야 합니다.");
            }

            var values = new List<ProtocolConstant>();
            if (table.Value.TryGetProperty("values", out var entries))
            {
                foreach (var entry in entries.EnumerateObject())
                {
                    if (!IdentifierPattern().IsMatch(entry.Name))
                    {
                        errors.Add($"{where}.{entry.Name}: 상수 이름은 camelCase 식별자여야 합니다.");
                    }

                    var value = entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("value", out var inner) ? inner : entry.Value;
                    string? literal = type == "string"
                        ? value.ValueKind == JsonValueKind.String && ConstantTextPattern().IsMatch(value.GetString()!) ? $"\"{value.GetString()}\"" : null
                        : value.ValueKind == JsonValueKind.Number && value.TryGetByte(out var number) ? number.ToString(CultureInfo.InvariantCulture) : null;
                    if (literal is null)
                    {
                        errors.Add($"{where}.{entry.Name}: 값이 {type} 이 아닙니다 (string 은 영문 · 숫자 · . _ - 만).");
                        continue;
                    }

                    if (values.Exists(v => v.Name == entry.Name || v.Literal == literal))
                    {
                        errors.Add($"{where}.{entry.Name}: 이름이나 값이 겹칩니다.");
                    }

                    values.Add(new ProtocolConstant(entry.Name, literal, GetString(entry.Value, "doc")));
                }
            }

            if (values.Count == 0)
            {
                errors.Add($"{where}: values 가 비었습니다.");
            }

            result.Add(new ProtocolConstants(table.Name, clientName, GetString(table.Value, "doc"), type == "string",
                !table.Value.TryGetProperty("clientCSharp", out var clientCSharp) || clientCSharp.ValueKind != JsonValueKind.False, values));
        }

        return result;
    }

    private static bool ContainsCycle(string target, ProtocolType current, Dictionary<string, ProtocolType> structs, HashSet<string> visiting)
    {
        if (!visiting.Add(current.Name))
        {
            return false;
        }

        foreach (var field in current.Fields)
        {
            var name = field.Type.Struct ?? field.Type.Element?.Struct;
            if (name is null || !structs.TryGetValue(name, out var next))
            {
                continue;
            }

            if (name == target || ContainsCycle(target, next, structs, visiting))
            {
                return true;
            }
        }

        return false;
    }

    private static FieldType? ParseType(string text, IReadOnlySet<string> structs, string where, List<string> errors)
    {
        var list = ListPattern().Match(text);
        if (list.Success)
        {
            var element = ParseType(list.Groups[1].Value.Trim(), structs, where, errors);
            if (element is { IsList: true })
            {
                errors.Add($"{where}: list 안에 list 는 지원하지 않습니다 (구조체로 감싸세요).");
                return null;
            }

            return element is null ? null : new FieldType($"list<{element.Text}>", null, null, element);
        }

        if (Primitives.Contains(text))
        {
            return new FieldType(text, text, null, null);
        }

        if (structs.Contains(text))
        {
            return new FieldType(text, null, text, null);
        }

        errors.Add($"{where}: 알 수 없는 타입 '{text}' (지원: {string.Join(", ", Primitives)}, list<T>, 구조체 이름).");
        return null;
    }

    private sealed record RawType(string Name, bool IsStruct, ushort Id, string Direction, string? Doc, List<(string Name, string Type, string? Doc, bool Optional)> Fields);

    private static List<RawType> ReadTypes(JsonElement root, string property, bool isStruct, List<string> errors)
    {
        var result = new List<RawType>();
        if (!root.TryGetProperty(property, out var section))
        {
            return result;
        }

        foreach (var entry in section.EnumerateObject())
        {
            var name = entry.Name;
            if (!TypeNamePattern().IsMatch(name))
            {
                errors.Add($"{property}.{name}: 이름은 PascalCase 식별자여야 합니다.");
            }

            ushort id = 0;
            var direction = "both";
            if (!isStruct)
            {
                var idText = GetString(entry.Value, "id");
                if (idText is null || !TryParseId(idText, out id) || id == 0)
                {
                    errors.Add($"messages.{name}: id 는 1~0xFFFF 값이어야 합니다 (예: \"0x0101\").");
                }

                direction = GetString(entry.Value, "dir") ?? "";
                if (!Directions.Contains(direction))
                {
                    errors.Add($"messages.{name}: dir 은 c2s · s2c · both 중 하나여야 합니다.");
                }
            }

            var fields = new List<(string, string, string?, bool)>();
            if (entry.Value.TryGetProperty("fields", out var fieldsElement))
            {
                foreach (var field in fieldsElement.EnumerateObject())
                {
                    switch (field.Value.ValueKind)
                    {
                        case JsonValueKind.String:
                            fields.Add((field.Name, field.Value.GetString()!.Trim(), null, false));
                            break;
                        case JsonValueKind.Object when GetString(field.Value, "type") is { } type:
                            fields.Add((field.Name, type.Trim(), GetString(field.Value, "doc"),
                                field.Value.TryGetProperty("optional", out var opt) && opt.ValueKind == JsonValueKind.True));
                            break;
                        default:
                            errors.Add($"{name}.{field.Name}: 타입은 \"u16\" 또는 {{ \"type\": \"u16\", \"doc\": \"…\" }} 로 적습니다.");
                            break;
                    }
                }
            }

            result.Add(new RawType(name, isStruct, id, direction, GetString(entry.Value, "doc"), fields));
        }

        return result;
    }

    private static bool TryParseId(string text, out ushort id) =>
        text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ushort.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id)
            : ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    [GeneratedRegex(@"^list\s*<(.+)>$")]
    private static partial Regex ListPattern();

    [GeneratedRegex(@"^[a-z][A-Za-z0-9]*$")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex ConstantTextPattern();

    [GeneratedRegex(@"^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex TypeNamePattern();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
    private static partial Regex NamespacePattern();
}
