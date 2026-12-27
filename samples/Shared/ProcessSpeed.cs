using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Neo.Samples;

/// <summary>
/// Windows 의 전력 조절(EcoQoS) 끄기. 백그라운드 · 최소화된 창으로 띄운 프로세스를 Windows 가 저전력 코어에만 둘 수 있다 —
/// 저전력 코어가 따로 있는 PC(12세대 이후 Intel 등)에서 게임 서버 틱과 부하 측정이 몇 배 느려진다 (docs/MMORPG_SERVER_DESIGN.md §10 "1,000명 TLS 부하").
/// 샘플 서버와 봇 도구(tools/Neo.World.Bots) · 속도 도구(tools/Neo.SpeedCheck)가 이 파일을 함께 쓴다.
/// </summary>
internal static class ProcessSpeed
{
    private const int ProcessPowerThrottling = 4;
    private const uint ExecutionSpeed = 1;

    // ProcessPowerThrottling 은 Windows 10 1709 부터. kernel32 를 부르기 전에 본다 — 다른 운영체제에는 없다
    private static bool Supported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299);

    /// <summary>이 프로세스가 모든 코어를 쓰게 한다. Windows 가 아니거나 지원하지 않으면 아무것도 하지 않는다.</summary>
    /// <returns>적용했으면 true.</returns>
    public static bool UseAllCores() => Supported && UseAllCores(GetCurrentProcess());

    /// <summary>이 프로세스가 띄운 다른 프로세스도 (측정 도구가 띄운 서버).</summary>
    public static bool UseAllCores(Process process) => Supported && UseAllCores(process.Handle);

    private static bool UseAllCores(nint process)
    {
        // ControlMask 에 넣고 StateMask 에서 빼면 "조절하지 않음"
        var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = 0 };
        return SetProcessInformation(process, ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(nint process, int informationClass, ref PowerThrottlingState information, int size);
}
