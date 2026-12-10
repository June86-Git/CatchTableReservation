using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// 예약/웨이팅/매장 조회에서 함께 쓰는 화면 조작
/// </summary>
internal static class PageHelpers
{
    private static readonly Regex SlotLabelRegex = new(CatchTableSelectors.SlotLabelPattern);

    public static async Task<bool> IsInViewportAsync(IPage page, ILocator element)
    {
        var box = await element.BoundingBoxAsync();
        var viewportWidth = page.ViewportSize?.Width ?? int.MaxValue;
        return box is not null && box.X >= 0 && box.X + box.Width <= viewportWidth;
    }

    /// <summary>인원 라디오 버튼을 누른다. 없으면 예외를 던진다.</summary>
    public static async Task SelectPartySizeAsync(IPage page, int partySize)
    {
        await PartySizeLabel(page, partySize).ClickAsync();
    }

    /// <summary>인원 라디오 버튼이 화면에 있을 때만 누른다.</summary>
    public static async Task<bool> TrySelectPartySizeAsync(IPage page, int partySize)
    {
        var label = PartySizeLabel(page, partySize);
        if (await label.CountAsync() == 0) return false;

        await label.ClickAsync();
        return true;
    }

    private static ILocator PartySizeLabel(IPage page, int partySize) =>
        page.Locator(string.Format(CultureInfo.InvariantCulture, CatchTableSelectors.PartySizeLabelFormat, partySize)).First;

    /// <summary>
    /// 테이블 타입 같은 선택지가 있고 아직 고르지 않았으면 선택 가능한 첫 번째 항목을 고른다.
    /// </summary>
    public static async Task SelectFirstPreOptionAsync(IPage page, Action<string> log)
    {
        if (await page.Locator(CatchTableSelectors.PreOptionChecked).CountAsync() > 0) return;

        var option = page.Locator(CatchTableSelectors.PreOptionRadio).First;
        if (await option.CountAsync() == 0) return;

        await option.ClickAsync();
        log($"선택: {await option.GetAttributeAsync("aria-label")}");
    }

    /// <summary>
    /// 로그인 창이 떠 있으면 진행할 수 없으므로 예외를 던진다. (재시도하지 않고 멈추게 한다)
    /// </summary>
    public static async Task EnsureLoggedInAsync(IPage page)
    {
        if (await page.GetByText(CatchTableSelectors.LoginSheetText).First.IsVisibleAsync())
        {
            throw new InvalidOperationException("로그인이 필요합니다. [브라우저 열기]로 로그인한 뒤 다시 시작해 주세요.");
        }
    }

    /// <summary>"오후 6:00" 또는 "18:00"을 시각으로 바꾼다. 형식이 다르면 null.</summary>
    public static TimeOnly? ParseSlotLabel(string text)
    {
        var match = SlotLabelRegex.Match(text);
        if (!match.Success) return null;

        var hour = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        hour = match.Groups[1].Value switch
        {
            "오전" => hour % 12,
            "오후" => hour % 12 + 12,
            _ => hour,
        };

        return hour < 24 && minute < 60 ? new TimeOnly(hour, minute) : null;
    }

    /// <summary>"오후 6:00" 형식으로 표시한다.</summary>
    public static string FormatSlotLabel(TimeOnly time)
    {
        var period = time.Hour < 12 ? "오전" : "오후";
        var hour12 = time.Hour % 12 == 0 ? 12 : time.Hour % 12;
        return $"{period} {hour12}:{time.Minute:00}";
    }
}
