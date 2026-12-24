namespace Neo.Client.World;

public static partial class WorldDisconnectReasons
{
    /// <summary>다시 들어가도 소용없는 사유 (다른 곳에서 들어옴 · 제재 · 게임이 내보냄 · 프로토콜).</summary>
    public static bool IsFinal(byte reason) => reason is Duplicate or Sanctioned or Kicked or ProtocolError or FrameTooLarge;
}
