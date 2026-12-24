using Neo.CodeGen.Protocol;

namespace Neo.CodeGen.Tests;

/// <summary>월드 패킷 스키마 → C# · TS (neo-codegen protocol, docs/MMORPG_SERVER_DESIGN.md §5.2).</summary>
public sealed class ProtocolTests
{
    private const string Schema = """
        {
          "structs": {
            "Pos": { "fields": { "x": "q16", "z": "q16" } }
          },
          "messages": {
            "Move": { "id": "0x0101", "dir": "c2s", "doc": "이동", "fields": { "seq": "u16", "at": "Pos", "path": "list<Pos>", "note": { "type": "string", "doc": "메모" } } },
            "Hello": { "id": "16", "dir": "both", "fields": {} }
          }
        }
        """;

    [Fact]
    public void Parses_fields_in_declared_order_with_types()
    {
        var schema = ProtocolSchemaLoader.Parse(Schema);

        var move = Assert.Single(schema.Messages, m => m.Name == "Move");
        Assert.Equal(0x0101, move.Id);
        Assert.Equal(["seq", "at", "path", "note"], move.Fields.Select(f => f.Name));
        Assert.Equal("Pos", move.Fields[1].Type.Struct);
        Assert.True(move.Fields[2].Type.IsList);
        Assert.Equal("Pos", move.Fields[2].Type.Element!.Struct);
        Assert.Equal("메모", move.Fields[3].Doc);
        Assert.Equal(16, schema.Messages.Single(m => m.Name == "Hello").Id);
        Assert.Equal("Neo.World.Protocol", schema.CSharpNamespace);
    }

    [Theory]
    [InlineData("""{ "messages": { "A": { "id": "0x1", "dir": "c2s" }, "B": { "id": "1", "dir": "s2c" } } }""", "겹칩니다")]
    [InlineData("""{ "messages": { "A": { "id": "0", "dir": "c2s" } } }""", "id 는")]
    [InlineData("""{ "messages": { "A": { "id": "1", "dir": "up" } } }""", "dir 은")]
    [InlineData("""{ "messages": { "A": { "id": "1", "dir": "c2s", "fields": { "x": "u64" } } } }""", "알 수 없는 타입")]
    [InlineData("""{ "messages": { "A": { "id": "1", "dir": "c2s", "fields": { "x": "list<list<u8>>" } } } }""", "list 안에 list")]
    [InlineData("""{ "structs": { "S": { "fields": { "xs": "list<u8>" } } } }""", "구조체에는 list")]
    [InlineData("""{ "structs": { "S": { "fields": { "t": "T" } }, "T": { "fields": { "s": "S" } } } }""", "자기 자신을")]
    [InlineData("""{ "messages": { "A": { "id": "1", "dir": "c2s", "fields": { "Bad": "u8" } } } }""", "camelCase")]
    [InlineData("""{ "messages": { "A": { "id": "1", "dir": "c2s", "fields": { "write": "u8" } } } }""", "생성 코드가 쓰는 이름")]
    [InlineData("""{ "messages": { "a": { "id": "1", "dir": "c2s" } } }""", "PascalCase")]
    [InlineData("""{ "messages": { "A": { "id": "1", "dir": "c2s", "fields": { "xs": { "type": "list<u8>", "optional": true } } } } }""", "list 는 선택 필드가 될 수 없습니다")]
    [InlineData("""{ "structs": { "S": { "fields": { "a": { "type": "u8", "optional": true }, "b": { "type": "u8", "optional": true }, "c": { "type": "u8", "optional": true }, "d": { "type": "u8", "optional": true }, "e": { "type": "u8", "optional": true }, "f": { "type": "u8", "optional": true }, "g": { "type": "u8", "optional": true }, "h": { "type": "u8", "optional": true }, "i": { "type": "u8", "optional": true } } } } }""", "8개까지")]
    [InlineData("""{ "constants": { "codes": { "values": { "ok": 0 } } } }""", "PascalCase")]
    [InlineData("""{ "constants": { "Codes": { "values": { "ok": 256 } } } }""", "u8 이 아닙니다")]
    [InlineData("""{ "constants": { "Codes": { "values": { "ok": 0, "no": 0 } } } }""", "겹칩니다")]
    [InlineData("""{ "constants": { "Codes": { "type": "string", "values": { "ok": "a\"b" } } } }""", "string 이 아닙니다")]
    [InlineData("""{ "constants": { "Codes": { "values": {} } } }""", "비었습니다")]
    [InlineData("""{ "structs": { "Codes": { "fields": { "a": "u8" } } }, "constants": { "Codes": { "values": { "ok": 0 } } } }""", "두 번 정의")]
    public void Rejects_invalid_schemas(string json, string expected)
    {
        var ex = Assert.Throws<ProtocolSchemaException>(() => ProtocolSchemaLoader.Parse(json));
        Assert.Contains(ex.Errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    /// <summary>결과 코드 · 종류는 한 곳(constants)에서 서버 · C# 클라이언트 · TS 클라이언트로.</summary>
    [Fact]
    public void Constants_are_generated_for_the_server_and_both_clients()
    {
        const string constants = """
            "client": { "prefix": "Game", "csharp": { "namespace": "Game.Client", "output": "c.cs" }, "typescript": { "output": "c.ts", "from": "@game/protocol" } },
            "constants": {
              "MoveCodes": { "doc": "이동 결과", "values": { "ok": 0, "tooFar": { "value": 3, "doc": "너무 <멀다>" } } },
              "ErrorCodes": { "client": "GameErrors", "type": "string", "values": { "notFound": "game.not_found" } }
            },
            """;
        var schema = ProtocolSchemaLoader.Parse(Schema.Insert(1, constants));
        Assert.Equal(ProtocolSchemaLoader.Parse(Schema).Hash, schema.Hash); // 코드를 더해도 옛 클라이언트가 들어온다

        var server = ProtocolCSharpEmitter.Emit(schema);
        Assert.Contains("public static partial class MoveCodes", server);
        Assert.Contains("    /// <summary>너무 &lt;멀다&gt;</summary>\n    public const byte TooFar = 3;", server);
        Assert.Contains("public const string NotFound = \"game.not_found\";", server);

        var client = ProtocolCSharpEmitter.EmitClientConstants(schema);
        Assert.Contains("namespace Game.Client;", client);
        Assert.Contains("public static partial class GameMoveCodes", client);
        Assert.Contains("public static partial class GameErrors", client);

        Assert.Contains("export const MoveCodes = {\n  ok: 0,\n  /** 너무 <멀다> */\n  tooFar: 3,\n} as const;", ProtocolTypeScriptEmitter.Emit(schema));
        Assert.Contains("export {\n  ErrorCodes as GameErrors,\n  MoveCodes as GameMoveCodes,\n} from \"@game/protocol\";", ProtocolTypeScriptEmitter.EmitClientConstants(schema));
    }

    [Fact]
    public void Schema_hash_changes_with_layout_but_not_docs()
    {
        var a = ProtocolSchemaLoader.Parse(Schema).Hash;
        Assert.Equal(a, ProtocolSchemaLoader.Parse(Schema.Replace("\"doc\": \"이동\"", "\"doc\": \"이동 입력\"")).Hash);
        Assert.NotEqual(a, ProtocolSchemaLoader.Parse(Schema.Replace("\"seq\": \"u16\"", "\"seq\": \"u32\"")).Hash);
        Assert.NotEqual(a, ProtocolSchemaLoader.Parse(Schema.Replace("0x0101", "0x0102")).Hash);
    }

    [Fact]
    public void CSharp_output_uses_reusable_classes_value_structs_and_exact_sizes()
    {
        var cs = ProtocolCSharpEmitter.Emit(ProtocolSchemaLoader.Parse(Schema));

        Assert.StartsWith("// <auto-generated>", cs);
        Assert.DoesNotContain("\r", cs);
        Assert.Contains("public partial struct Pos : IWorldMessage", cs);
        Assert.Contains("public sealed partial class Move : IWorldMessage", cs);
        Assert.Contains("public const ushort TypeId = 0x0101;", cs);
        Assert.Contains("public const ushort Move = 0x0101;", cs);
        Assert.Contains("public List<Pos> Path { get; } = new List<Pos>();", cs);
        Assert.Contains("var size = 2;", cs); // seq 만 고정 크기
        Assert.Contains("size += At.GetSize();", cs);
        Assert.Contains("size += Path[i].GetSize();", cs);
        Assert.Contains("Path.Clear();", cs);
        Assert.Contains("var pathCount = reader.ReadCount();", cs);
        Assert.Contains("writer.WriteString(Note);", cs);
        Assert.Contains("Note = reader.ReadString();", cs);
    }

    [Fact]
    public void TypeScript_output_reads_fields_in_order_and_registers_codecs()
    {
        var ts = ProtocolTypeScriptEmitter.Emit(ProtocolSchemaLoader.Parse(Schema));

        Assert.Contains("export interface Move {", ts);
        Assert.Contains("  path: Pos[];", ts);
        Assert.Contains("export const Move: WorldMessageCodec<Move> = {", ts);
        Assert.Contains("    at: Pos.read(r),", ts);
        Assert.Contains("    path: r.readList(() => Pos.read(r)),", ts);
        Assert.Contains("    for (const item of m.path) Pos.write(w, item);", ts);
        Assert.Contains("  size: () => 0,", ts); // Hello: 필드 없음
        Assert.Contains("  [0x0101, Move as WorldMessageCodec<unknown>],", ts);
        Assert.Contains("export const SCHEMA_HASH = 0x", ts);
    }

    private const string OptionalSchema = """
        {
          "structs": {
            "Delta": { "fields": { "id": "varint", "x": { "type": "q16", "optional": true }, "name": { "type": "string", "optional": true } } }
          }
        }
        """;

    [Fact]
    public void Optional_fields_get_a_presence_mask_and_change_the_hash()
    {
        var schema = ProtocolSchemaLoader.Parse(OptionalSchema);
        var delta = Assert.Single(schema.Structs);
        Assert.Equal(["x", "name"], delta.OptionalFields.Select(f => f.Name));
        Assert.NotEqual(schema.Hash, ProtocolSchemaLoader.Parse(OptionalSchema.Replace("\"optional\": true }, \"name\"", "\"optional\": false }, \"name\"")).Hash);

        var cs = ProtocolCSharpEmitter.Emit(schema);
        Assert.Contains("public ushort? X { get; set; }", cs);
        Assert.Contains("public string? Name { get; set; }", cs);
        Assert.Contains("var size = 1;", cs); // 마스크만 고정 (id 는 varint)
        Assert.Contains("if (X.HasValue) size += 2;", cs);
        Assert.Contains("if (X.HasValue) mask |= 0x01;", cs);
        Assert.Contains("if (Name is not null) mask |= 0x02;", cs);
        Assert.Contains("writer.WriteU8(mask);", cs);
        Assert.Contains("if ((mask & ~0x03) != 0) throw new WorldProtocolException(", cs);

        var ts = ProtocolTypeScriptEmitter.Emit(schema);
        Assert.Contains("  x?: number;", ts);
        Assert.Contains("  name?: string;", ts);
        Assert.Contains("(m.x !== undefined ? 0x01 : 0)", ts);
        Assert.Contains("    if (mask & 0x02) m.name = r.readString();", ts);
    }

    /// <summary>저장소의 model/world/protocol.json 으로 만든 결과가 커밋된 파일과 같다 (CI 가 생성 누락을 잡는다).</summary>
    [Fact]
    public void Committed_world_protocol_code_is_up_to_date()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Neo.net.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var path = Path.Combine(root.FullName, "model", "world", "protocol.json");
        var schema = ProtocolSchemaLoader.LoadFile(path, out var baseDirectory);
        var outputs = ProtocolGenerator.Plan(schema, baseDirectory);

        Assert.Equal(4, outputs.Count); // 서버 C# · TS 프로토콜 · 클라이언트 상수 둘
        var stale = ProtocolGenerator.Stale(outputs);
        Assert.True(stale.Count == 0,
            "생성 결과가 다릅니다 — dotnet run --project tools/Neo.CodeGen -- protocol model/world/protocol.json 후 커밋하세요: "
            + string.Join(", ", stale.Select(o => Path.GetFileName(o.Path))));
    }
}
