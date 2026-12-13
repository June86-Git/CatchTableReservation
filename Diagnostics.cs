using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// 진행이 막힌 화면을 스크린샷과 HTML로 저장한다. 처음 보는 팝업/화면에 대응할 때 참고한다.
/// 상시 감시에서 같은 실패가 반복돼도 폴더가 커지지 않도록 같은 사유는 일정 시간에 한 번, 전체 개수도 제한한다.
/// </summary>
internal sealed class Diagnostics(Action<string> log)
{
    private const int MaxSnapshots = 30;
    private static readonly TimeSpan SameReasonInterval = TimeSpan.FromMinutes(10);

    private readonly Dictionary<string, DateTime> _lastSavedByReason = [];
    private int _savedCount;

    public async Task SaveAsync(IPage page, string reason)
    {
        if (_savedCount >= MaxSnapshots) return;
        if (_lastSavedByReason.TryGetValue(reason, out var last) && DateTime.Now - last < SameReasonInterval) return;

        _lastSavedByReason[reason] = DateTime.Now;
        _savedCount++;
        var basePath = Path.Combine(AppPaths.SnapshotDir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{FileSafe(reason)}");
        try
        {
            Directory.CreateDirectory(AppPaths.SnapshotDir);
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = basePath + ".png", FullPage = true });
            await File.WriteAllTextAsync(basePath + ".html", $"<!-- {page.Url} | {reason} -->\n{await page.ContentAsync()}");
            log($"막힌 화면을 저장했습니다: {basePath}.png");
        }
        catch (Exception ex) when (ex is PlaywrightException or IOException or UnauthorizedAccessException)
        {
            log($"막힌 화면 저장에 실패했습니다: {ex.Message.Split('\n')[0]}");
        }
    }

    // 파일 이름에 쓸 수 없는 문자를 빼고 짧게 줄인다
    private static string FileSafe(string text)
    {
        var safe = Regex.Replace(text, $"[{Regex.Escape(new string(Path.GetInvalidFileNameChars()))}\\s]+", "_");
        return safe.Length > 40 ? safe[..40] : safe;
    }
}
