//-:cnd:noEmit
#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices
{
    /// <summary>netstandard2.1 에서 record · init 을 쓰기 위한 컴파일러 표식 (공개하지 않는다 — 받는 쪽의 같은 이름 타입과 충돌하지 않게).</summary>
    internal static class IsExternalInit
    {
    }
}
#endif
//+:cnd:noEmit
