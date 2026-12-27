using System.Text.Json;
using System.Text.RegularExpressions;

namespace Neo.Board.Tests;

/// <summary>
/// 웹 화면(TypeScript)이 적어 둔 interface · type 을 읽어, 서버가 보낸 JSON 에 화면이 읽는 필드가 그 모양으로 있는지 본다.
/// 이 샘플이 쓰는 문법만 안다: 필드 · 배열 · 튜플 · 합집합 · 객체 · 글자 값 · extends.
/// </summary>
internal sealed partial class TsShape
{
    private abstract record Shape;
    private sealed record Name(string Text) : Shape;
    private sealed record ListOf(Shape Item) : Shape;
    private sealed record Tuple(List<Shape> Items) : Shape;
    private sealed record Union(List<Shape> Options) : Shape;
    private sealed record Fields(string? Base, List<(string Name, bool Optional, Shape Shape)> Items) : Shape;

    private readonly Dictionary<string, Lazy<Shape>> _types = [];
    private List<string> _tokens = [];
    private int _at;

    /// <summary>같은 이름은 뒤에 적은 파일의 것을 쓴다. 쓰는 타입만 읽으므로 다른 문법이 섞여 있어도 된다.</summary>
    public TsShape(params string[] files)
    {
        foreach (var source in files.Select(File.ReadAllText))
        foreach (Match start in Declaration().Matches(source))
            _types[start.Groups["name"].Value] = new(() =>
            {
                _tokens = [.. Token().Matches(source[(start.Index + start.Length)..]).Select(m => m.Value).Where(t => !t.StartsWith("//") && !t.StartsWith("/*"))];
                _at = 0;
                return start.Groups["kind"].Value == "type" ? ReadUnion() : ReadFields(start.Groups["base"].Value);
            });
    }

    /// <summary>맞지 않는 첫 자리와 이유. 맞으면 null.</summary>
    public string? Mismatch(JsonElement value, string type) => Check(value, new Name(type), type);

    private string? Check(JsonElement value, Shape shape, string path)
    {
        switch (shape)
        {
            case Name { Text: "unknown" }: return null;
            case Name { Text: "string" }: return Kind(JsonValueKind.String);
            case Name { Text: "number" }: return Kind(JsonValueKind.Number);
            case Name { Text: "boolean" }: return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : Wrong("boolean");
            case Name { Text: "true" }: return Kind(JsonValueKind.True);
            case Name { Text: "null" }: return Kind(JsonValueKind.Null);
            case Name { Text: ['"', ..] literal }: return value.ValueKind == JsonValueKind.String && value.GetString() == literal.Trim('"') ? null : Wrong(literal);
            case Name name: return _types.TryGetValue(name.Text, out var known) ? Check(value, known.Value, path) : $"{path}: 모르는 타입 {name.Text}";
            case ListOf list:
                return Kind(JsonValueKind.Array) ?? value.EnumerateArray().Select((v, i) => Check(v, list.Item, $"{path}[{i}]")).FirstOrDefault(e => e is not null);
            case Tuple tuple:
                return Kind(JsonValueKind.Array) ?? (value.GetArrayLength() != tuple.Items.Count ? Wrong($"{tuple.Items.Count}개짜리 배열")
                    : value.EnumerateArray().Select((v, i) => Check(v, tuple.Items[i], $"{path}[{i}]")).FirstOrDefault(e => e is not null));
            case Union union:
                var errors = union.Options.Select(o => Check(value, o, path)).ToList();
                return errors.Contains(null) ? null : errors.FirstOrDefault(e => !e!.StartsWith(path + ": ", StringComparison.Ordinal)) ?? errors[0];
            case Fields fields:
                if (Kind(JsonValueKind.Object) is { } notObject) return notObject;
                if (fields.Base is { } parent && Check(value, new Name(parent), path) is { } inherited) return inherited;
                return fields.Items.Select(f => value.TryGetProperty(f.Name, out var v) ? Check(v, f.Shape, $"{path}.{f.Name}")
                    : f.Optional ? null : $"{path}.{f.Name}: 서버가 보내지 않는다").FirstOrDefault(e => e is not null);
            default: throw new InvalidOperationException(shape.ToString());
        }

        string? Kind(JsonValueKind kind) => value.ValueKind == kind ? null : Wrong(kind.ToString());
        string Wrong(string expected) => $"{path}: {expected} 이어야 하는데 {value.ValueKind}";
    }

    private Shape ReadUnion()
    {
        if (Peek("|")) _at++;
        var options = new List<Shape> { ReadList() };
        while (Peek("|")) { _at++; options.Add(ReadList()); }
        return options.Count == 1 ? options[0] : new Union(options);
    }

    private Shape ReadList()
    {
        Shape shape;
        if (Peek("(")) { _at++; shape = ReadUnion(); Skip(")"); }
        else if (Peek("{")) { shape = ReadFields(""); }
        else if (Peek("["))
        {
            _at++;
            var items = new List<Shape>();
            while (!Peek("]")) { if (_tokens[_at + 1] == ":") _at += 2; items.Add(ReadUnion()); if (Peek(",")) _at++; }
            _at++;
            shape = new Tuple(items);
        }
        else shape = new Name(_tokens[_at++]);
        while (Peek("[") && _tokens[_at + 1] == "]") { _at += 2; shape = new ListOf(shape); }
        return shape;
    }

    private Fields ReadFields(string parent)
    {
        Skip("{");
        var items = new List<(string, bool, Shape)>();
        while (!Peek("}"))
        {
            var name = _tokens[_at++];
            var optional = Peek("?");
            if (optional) _at++;
            Skip(":");
            items.Add((name, optional, ReadUnion()));
            if (Peek(";")) _at++;
        }
        _at++;
        return new(parent.Length == 0 ? null : parent, items);
    }

    private bool Peek(string token) => _tokens[_at] == token;

    private void Skip(string token)
    {
        if (_tokens[_at++] != token) throw new FormatException($"'{token}' 이어야 하는데 '{_tokens[_at - 1]}' — TsShape 가 모르는 문법입니다.");
    }

    [GeneratedRegex(@"^(?:export )?(?<kind>interface|type) (?<name>\w+)(?: extends (?<base>\w+))?(?: =)?", RegexOptions.Multiline)]
    private static partial Regex Declaration();

    [GeneratedRegex("""//.*|/\*[\s\S]*?\*/|"[^"]*"|\w+|[^\s\w]""")]
    private static partial Regex Token();
}
