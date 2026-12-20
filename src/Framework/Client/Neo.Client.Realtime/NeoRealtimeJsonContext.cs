using System.Text.Json;
using System.Text.Json.Serialization;

namespace Neo.Client.Realtime;

/// <summary>
/// 실시간 연결의 프레임워크 메시지(<see cref="KickedMessage"/> · <see cref="PresenceChangedMessage"/>)용 소스 생성 컨텍스트.
/// 허브 페이로드 직렬화의 맨 앞에 들어가 <c>AllowReflectionSerialization = false</c> (IL2CPP · AOT) 에서도 kick · 접속 알림이 온다.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(KickedMessage))]
[JsonSerializable(typeof(PresenceChangedMessage))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(long))]
internal sealed partial class NeoRealtimeJsonContext : JsonSerializerContext
{
}
