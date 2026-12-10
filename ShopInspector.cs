using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// 매장 페이지에서 예약/웨이팅 여부, 예약 오픈 일정, 시간 슬롯을 읽는다.
/// </summary>
internal static class ShopInspector
{
    private const float SectionWaitMs = 10000;
    private const int MaxDatesToTry = 5;
    private static readonly TimeSpan SlotWaitTime = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan SlotPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// 매장이 예약/웨이팅 중 무엇을 받는지 확인한다.
    /// </summary>
    public static async Task<(bool HasReservation, bool HasWaiting)> ReadSectionsAsync(IPage page, Action<string> log)
    {
        var services = await ReadServicesAsync(page, log);
        return (services.HasReservation, services.HasWaiting);
    }

    /// <summary>
    /// 매장 정보 API의 serviceTypes로 운영 방식을 판단한다.
    /// (페이지 섹션 제목은 "기다림 없이 웨이팅"처럼 매장마다 달라서 API를 우선한다)
    /// API를 쓸 수 없으면 페이지 섹션 제목으로 판단한다.
    /// </summary>
    private static async Task<ShopServices> ReadServicesAsync(IPage page, Action<string> log)
    {
        try
        {
            return await CatchTableApi.GetShopServicesAsync(page, CatchTableApi.ShopAliasFromUrl(page.Url));
        }
        catch (Exception ex) when (ex is CatchTableApiException or PlaywrightException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log($"매장 유형 API 확인 실패, 페이지 제목으로 판단합니다: {ex.Message.Split('\n')[0]}");
            var (hasReservation, hasWaiting) = await ReadSectionsFromPageAsync(page);
            return new ShopServices("", hasReservation, hasWaiting, HasRemoteWaiting: hasWaiting);
        }
    }

    private static async Task<(bool HasReservation, bool HasWaiting)> ReadSectionsFromPageAsync(IPage page)
    {
        var anySection = page.Locator($"{CatchTableSelectors.ReservationSectionTitle}, {CatchTableSelectors.WaitingSectionTitle}").First;
        try
        {
            await anySection.WaitForAsync(new LocatorWaitForOptions { Timeout = SectionWaitMs });
        }
        catch (TimeoutException ex)
        {
            throw new InvalidOperationException("매장 페이지에서 예약/웨이팅 영역을 찾지 못했습니다. 매장 URL을 확인해 주세요.", ex);
        }

        var hasReservation = await page.Locator(CatchTableSelectors.ReservationSectionTitle).CountAsync() > 0;
        var hasWaiting = await page.Locator(CatchTableSelectors.WaitingSectionTitle).CountAsync() > 0;
        return (hasReservation, hasWaiting);
    }

    /// <summary>
    /// 추천 표시용 매장 정보를 모두 읽는다. 시간 슬롯을 읽느라 예약 시트를 열었다 닫는다.
    /// </summary>
    public static async Task<ShopInfo> InspectAsync(IPage page, Action<string> log)
    {
        var services = await ReadServicesAsync(page, log);
        var (hasReservation, hasWaiting) = (services.HasReservation, services.HasWaiting);
        var name = (await page.Locator(CatchTableSelectors.ShopTitle).First.InnerTextAsync()).Trim();
        var url = page.Url.Split('?')[0];

        var (openTime, period) = hasReservation ? await ReadOpenScheduleAsync(page) : (null, null);
        var waitingStatus = hasWaiting ? await ReadWaitingStatusAsync(page) : null;
        var waitingSchedule = hasWaiting ? await ReadWaitingScheduleAsync(page, log) : null;
        var slotTimes = hasReservation ? await ReadSlotTimesAsync(page, log) : [];

        return new ShopInfo
        {
            Name = name,
            Url = url,
            HasReservation = hasReservation,
            HasWaiting = hasWaiting,
            HasRemoteWaiting = services.HasRemoteWaiting,
            OpenTime = openTime,
            ReservablePeriod = period,
            SlotTimes = slotTimes,
            WaitingStatus = waitingStatus,
            WaitingToday = waitingSchedule?.Today,
            RecommendedWaitingOpen = waitingSchedule?.Recommended,
            WeeklyStartTime = waitingSchedule?.WeeklyStart,
        };
    }

    /// <summary>
    /// 웨이팅 API로 오늘 운영 시간과 요일별 기본 시작 시각을 읽어 오픈 일시를 추천한다.
    /// 읽지 못해도 조회 자체는 계속하도록 로그만 남기고 null을 돌려준다.
    /// </summary>
    private static async Task<(WaitingStatus Today, DateTime? Recommended, TimeOnly? WeeklyStart)?> ReadWaitingScheduleAsync(IPage page, Action<string> log)
    {
        try
        {
            var shopRef = await CatchTableApi.GetShopRefAsync(page, CatchTableApi.ShopAliasFromUrl(page.Url));
            var today = await CatchTableApi.GetWaitingStatusAsync(page, shopRef);

            // 오늘 운영 시작이 이미 지났으면 내일 같은 시각을 추천한다
            DateTime? recommended = today.OperationStart is { } start
                ? (start > DateTime.Now ? start : start.AddDays(1))
                : null;
            var weeklyStart = recommended is { } day
                ? await CatchTableApi.GetWeeklyStartTimeAsync(page, shopRef, day.DayOfWeek)
                : null;
            return (today, recommended, weeklyStart);
        }
        catch (Exception ex) when (ex is CatchTableApiException or PlaywrightException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log($"웨이팅 운영 시간을 읽지 못했습니다: {ex.Message.Split('\n')[0]}");
            return null;
        }
    }

    private static async Task<(DateTime? OpenTime, string? Period)> ReadOpenScheduleAsync(IPage page)
    {
        var section = page.Locator(CatchTableSelectors.OpenScheduleSection).First;
        if (await section.CountAsync() == 0) return (null, null);

        var text = await section.InnerTextAsync();
        var openMatch = Regex.Match(text, CatchTableSelectors.OpenSchedulePattern);
        var periodMatch = Regex.Match(text, CatchTableSelectors.ReservablePeriodPattern);

        return (
            openMatch.Success ? ToOpenTime(openMatch) : null,
            periodMatch.Success ? periodMatch.Value.Trim() : null);
    }

    // "11월 1일 오전 9:00"에는 연도가 없어서, 이미 지난 날짜면 다음 해로 본다
    private static DateTime ToOpenTime(Match match)
    {
        var month = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var hour = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) % 12;
        if (match.Groups[3].Value == "오후") hour += 12;
        var minute = int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture);

        var openTime = new DateTime(DateTime.Today.Year, month, day, hour, minute, 0);
        return openTime < DateTime.Now.AddDays(-1) ? openTime.AddYears(1) : openTime;
    }

    private static async Task<string> ReadWaitingStatusAsync(IPage page)
    {
        var items = await page.Locator(CatchTableSelectors.WaitingStatusItem).AllInnerTextsAsync();
        var dock = page.Locator(CatchTableSelectors.DockButton).Last;
        var dockText = await dock.CountAsync() > 0 ? (await dock.InnerTextAsync()).Trim() : "없음";

        // 매장마다 웨이팅 섹션 구조가 달라 팀 수 목록을 못 읽을 수 있다
        var status = string.Join(" / ", items.Select(NormalizeSpaces));
        return status.Length > 0 ? $"{status} (하단 버튼: {dockText})" : $"하단 버튼: {dockText}";
    }

    /// <summary>
    /// 예약 시트를 열어 선택 가능한 날짜를 차례로 눌러 보고, 날짜마다 다른 시간 슬롯을 모두 합친다.
    /// (마감된 슬롯은 화면에 안 나올 수 있어 하루만 보면 일부 시간이 빠진다)
    /// </summary>
    private static async Task<IReadOnlyList<TimeOnly>> ReadSlotTimesAsync(IPage page, Action<string> log)
    {
        await page.GetByText(CatchTableSelectors.ReserveButtonText, new PageGetByTextOptions { Exact = true }).Last.ClickAsync();

        var allTimes = new SortedSet<TimeOnly>();
        var days = page.Locator(CatchTableSelectors.SelectableCalendarDay);
        var count = await days.CountAsync();
        var tried = 0;
        for (var i = 0; i < count && tried < MaxDatesToTry; i++)
        {
            var day = days.Nth(i);
            if (!await PageHelpers.IsInViewportAsync(page, day)) continue;

            tried++;
            await day.ClickAsync();
            allTimes.UnionWith(await WaitForSlotTimesAsync(page));
        }

        log(allTimes.Count > 0
            ? $"열려 있는 날짜 {tried}일에서 시간 슬롯 {allTimes.Count}개를 읽었습니다."
            : "열려 있는 날짜에서 시간 슬롯을 찾지 못했습니다.");
        await page.ReloadAsync();
        return allTimes.ToList();
    }

    private static async Task<IReadOnlyList<TimeOnly>> WaitForSlotTimesAsync(IPage page)
    {
        var deadline = DateTime.Now + SlotWaitTime;
        do
        {
            var labels = await page.Locator(CatchTableSelectors.AnySlotButton).AllInnerTextsAsync();
            var times = labels
                .Select(PageHelpers.ParseSlotLabel)
                .OfType<TimeOnly>()
                .Distinct()
                .Order()
                .ToList();
            if (times.Count > 0) return times;

            await Task.Delay(SlotPollInterval);
        }
        while (DateTime.Now < deadline);

        return [];
    }

    private static string NormalizeSpaces(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();
}
