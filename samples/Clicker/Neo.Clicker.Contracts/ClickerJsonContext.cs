using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Neo.Clicker.Contracts;

/// <summary>
/// 이 계약의 System.Text.Json 소스 생성 컨텍스트 (서버와 같은 Web 기본값 — camelCase).
/// 클라이언트는 <c>NeoClientOptions.JsonTypeInfoResolvers</c> 에 <see cref="Default"/> 를 넣는다 — 리플렉션 없이 직렬화하므로
/// IL2CPP · NativeAOT(Unity · iOS) · 트리밍에서도 타입이 잘려 나가지 않는다. 확실히 하려면 <c>AllowReflectionSerialization = false</c>
/// (샘플 Godot 클라이언트가 그렇게 한다 — 여기 없는 타입을 보내면 바로 예외라 빠뜨린 것이 드러난다).
/// DTO 를 더하면 여기에도 한 줄 — 목록으로 받는 것은 목록 타입도.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ShopItemDto))]
[JsonSerializable(typeof(List<ShopItemDto>))]
[JsonSerializable(typeof(ShopItemDto[]))]
[JsonSerializable(typeof(ClickBatchRequest))]
[JsonSerializable(typeof(ClickResultDto))]
[JsonSerializable(typeof(PurchaseRequest))]
[JsonSerializable(typeof(PurchaseResultDto))]
[JsonSerializable(typeof(ActivityDto))]
[JsonSerializable(typeof(PlayerDto))]
[JsonSerializable(typeof(List<PlayerDto>))]
[JsonSerializable(typeof(IReadOnlyList<PlayerDto>))]
public sealed partial class ClickerJsonContext : JsonSerializerContext
{
}
