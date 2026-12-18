using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Neo.Starter.Contracts;

/// <summary>
/// 손으로 쓴 계약 DTO 의 System.Text.Json 소스 생성 컨텍스트 (서버와 같은 Web 기본값 — camelCase).
/// C# 클라이언트(Unity · Godot · .NET 앱)는 <c>NeoClientOptions.JsonTypeInfoResolvers</c> 에 <see cref="Default"/> 를 넣는다 —
/// 리플렉션이 없어 IL2CPP · NativeAOT · 트리밍에서도 안전하다 (<c>AllowReflectionSerialization = false</c> 로 확인).
/// neo-codegen 이 만드는 엔티티 · 액션 DTO 는 생성 컨텍스트(StarterClientJsonContext)에 따로 들어간다 — 여기는 손으로 쓴 것만.
/// DTO 를 더하면 여기에도 한 줄 (목록으로 받으면 목록 타입도).
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
#if (useSample)
[JsonSerializable(typeof(ItemDto))]
[JsonSerializable(typeof(List<ItemDto>))]
[JsonSerializable(typeof(SaveItemRequest))]
#endif
[JsonSerializable(typeof(string))]
public sealed partial class StarterJsonContext : JsonSerializerContext
{
}
