using System.Runtime.InteropServices;

namespace CatchTableReservation;

/// <summary>
/// 감시하는 동안 PC가 절전/화면 꺼짐(Modern Standby 포함)으로 들어가지 않게 한다.
/// 호출한 스레드 기준이므로 시작과 해제를 같은 스레드(UI 스레드)에서 한다.
/// </summary>
internal sealed class KeepAwake : IDisposable
{
    [Flags]
    private enum ExecutionState : uint
    {
        SystemRequired = 0x00000001,
        DisplayRequired = 0x00000002,
        Continuous = 0x80000000,
    }

    [DllImport("kernel32.dll")]
    private static extern ExecutionState SetThreadExecutionState(ExecutionState flags);

    private KeepAwake()
    {
    }

    public static KeepAwake Start(Action<string> log)
    {
        var previous = SetThreadExecutionState(ExecutionState.Continuous | ExecutionState.SystemRequired | ExecutionState.DisplayRequired);
        log(previous == 0
            ? "절전 방지 설정에 실패했습니다. 전원 설정에서 화면 끄기/절전을 '안 함'으로 바꿔 주세요."
            : "감시하는 동안 절전/화면 꺼짐을 막습니다. (노트북 덮개를 닫으면 멈출 수 있습니다)");
        return new KeepAwake();
    }

    public void Dispose() => SetThreadExecutionState(ExecutionState.Continuous);
}
