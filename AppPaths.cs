namespace CatchTableReservation;

/// <summary>
/// 프로그램이 쓰는 로컬 폴더
/// </summary>
internal static class AppPaths
{
    private static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CatchTableReservation");

    /// <summary>실행 로그 (날짜별 파일)</summary>
    public static readonly string LogDir = Path.Combine(DataDir, "logs");

    /// <summary>진행이 막혔을 때 저장하는 화면 (스크린샷 + HTML)</summary>
    public static readonly string SnapshotDir = Path.Combine(LogDir, "snapshots");
}
