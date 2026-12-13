using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// Playwright로 캐치테이블 웹 화면을 조작한다.
/// </summary>
public sealed class CatchTableBot(Action<string> log) : IAsyncDisposable
{
    private const string BaseUrl = "https://app.catchtable.co.kr/";
    private const float DefaultTimeoutMs = 5000;
    private const float SearchTimeoutMs = 15000;
    private const float NextButtonTimeoutMs = 1500;
    private const int MaxNextSteps = 3;
    private const int MaxMonthMoves = 12;
    private static readonly TimeSpan SearchReadyDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SearchWaitTime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SearchPollInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan SlotWaitTime = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan SlotPollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly Regex CancelDialogRegex = new(CatchTableSelectors.CancelDialogPattern);

    // 로그인 세션을 유지하기 위한 브라우저 프로필 폴더
    private static readonly string ProfileDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CatchTableReservation", "browser-profile");

    private readonly WaitingFlow _waitingFlow = new(log);
    private IPlaywright? _playwright;
    private IBrowserContext? _context;
    private IPage? _page;
    private (string ShopName, string Url)? _lastSearch;
    // 탭이 멈추면(메모리 부족 등) 닫히지 않은 채 쓸 수 없게 되므로 따로 표시한다
    private bool _crashed;

    public bool IsOpen => _page is { IsClosed: false } && !_crashed;

    /// <summary>
    /// 브라우저를 열고 캐치테이블 메인으로 이동한다. 이미 열려 있으면 그대로 둔다.
    /// </summary>
    public async Task OpenBrowserAsync()
    {
        if (IsOpen) return;

        await DisposeAsync();
        await InstallChromiumAsync();

        _playwright = await Playwright.CreateAsync();
        _context = await _playwright.Chromium.LaunchPersistentContextAsync(ProfileDir, new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = false,
            Locale = "ko-KR",
            TimezoneId = "Asia/Seoul",
            ViewportSize = new ViewportSize { Width = 480, Height = 900 },
        });
        _context.SetDefaultTimeout(DefaultTimeoutMs);

        _page = _context.Pages.Count > 0 ? _context.Pages[0] : await _context.NewPageAsync();
        _crashed = false;
        _page.Dialog += OnDialog;
        _page.Crash += (_, _) =>
        {
            _crashed = true;
            log("브라우저 탭이 멈췄습니다. 다음 확인 때 브라우저를 다시 엽니다.");
        };
        await _page.GotoAsync(BaseUrl);
        log("브라우저를 열었습니다. 로그인이 안 되어 있으면 브라우저에서 직접 로그인해 주세요.");
    }

    /// <summary>
    /// 매장 페이지로 이동한다. URL이 있으면 바로 이동하고, 없으면 업체명으로 검색한다.
    /// 같은 업체명은 한 번 찾은 주소를 다시 쓴다.
    /// </summary>
    public async Task GoToShopAsync(string shopName, string? shopUrl)
    {
        var page = RequirePage();
        if (!string.IsNullOrWhiteSpace(shopUrl))
        {
            await page.GotoAsync(shopUrl);
            return;
        }

        if (_lastSearch?.ShopName != shopName)
        {
            var foundUrl = await SearchShopUrlAsync(page, shopName);
            _lastSearch = (shopName, foundUrl);
            log($"매장 주소: {foundUrl}");
        }

        await page.GotoAsync(_lastSearch.Value.Url);
    }

    /// <summary>
    /// 현재 매장 페이지의 예약/웨이팅 섹션 유무를 확인한다.
    /// </summary>
    public Task<(bool HasReservation, bool HasWaiting)> ReadShopSectionsAsync() =>
        ShopInspector.ReadSectionsAsync(RequirePage(), log);

    /// <summary>
    /// 매장으로 이동해 추천 표시용 정보를 읽는다.
    /// </summary>
    public async Task<ShopInfo> InspectShopAsync(string shopName, string? shopUrl)
    {
        await GoToShopAsync(shopName, shopUrl);
        return await ShopInspector.InspectAsync(RequirePage(), log);
    }

    /// <summary>
    /// 업체명 일부로 추천 매장을 찾는다. (브라우저가 캐치테이블 페이지를 보고 있어야 한다)
    /// </summary>
    public Task<IReadOnlyList<ShopSuggestion>> AutocompleteAsync(string query) =>
        CatchTableApi.AutocompleteAsync(RequirePage(), query);

    /// <summary>
    /// 웨이팅 등록을 시도한다. 아직 웨이팅이 열리지 않았으면 false를 반환한다.
    /// </summary>
    public Task<bool> TryRegisterWaitingAsync(ReservationConfig config) =>
        _waitingFlow.TryRegisterAsync(RequirePage(), config);

    /// <summary>
    /// 예약 화면을 새로 열어 날짜/인원/시간을 고른다.
    /// 희망 시간 중 예약 가능한 슬롯이 없으면 false를 반환한다.
    /// </summary>
    public async Task<bool> TryReserveAsync(ReservationConfig config)
    {
        var page = RequirePage();
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.GetByText(CatchTableSelectors.ReserveButtonText, new PageGetByTextOptions { Exact = true }).Last.ClickAsync();

        await SelectDateAsync(page, config.ReservationDate);
        await PageHelpers.SelectPartySizeAsync(page, config.PartySize);

        var slot = await FindAvailableSlotAsync(page, config.PreferredTimes);
        if (slot is null) return false;

        // 시간 슬롯은 옆으로 넘기는 캐러셀이라 시트 밖에 잘려 있으면 마우스 클릭이 막힌다.
        // 위치와 상관없이 클릭 이벤트를 직접 보낸다.
        await slot.DispatchEventAsync("click");
        await ClickNextStepsAsync(page);
        await page.BringToFrontAsync();
        return true;
    }

    /// <summary>
    /// 브라우저 기본 알림창(alert/confirm)을 처리한다. Playwright는 처리기가 없으면 모두 '취소'로 닫아 버린다.
    /// 취소·삭제 같은 문구면 '취소', 그 외에는 '확인'을 누르고 문구를 로그에 남긴다.
    /// </summary>
    private async void OnDialog(object? sender, IDialog dialog)
    {
        try
        {
            if (CancelDialogRegex.IsMatch(dialog.Message))
            {
                log($"브라우저 알림창 → 취소: {dialog.Message}");
                await dialog.DismissAsync();
            }
            else
            {
                log($"브라우저 알림창 → 확인: {dialog.Message}");
                await dialog.AcceptAsync();
            }
        }
        catch (PlaywrightException ex)
        {
            log($"브라우저 알림창 처리 실패: {ex.Message.Split('\n')[0]}");
        }
    }

    private async Task InstallChromiumAsync()
    {
        log("Chromium 브라우저 확인 중... (처음 한 번은 다운로드로 시간이 걸립니다)");
        var exitCode = await Task.Run(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"Chromium 설치에 실패했습니다. (exit code {exitCode})");
        }
    }

    /// <summary>
    /// 업체명으로 검색해 매장 페이지 주소를 구한다.
    /// </summary>
    private async Task<string> SearchShopUrlAsync(IPage page, string shopName)
    {
        await page.GotoAsync(CatchTableSelectors.SearchPageUrl, new PageGotoOptions { Timeout = SearchTimeoutMs });

        // 페이지 준비 전에 검색하면 결과가 비어 나오므로 검색창이 뜬 뒤 잠시 더 기다린다
        var input = page.Locator(CatchTableSelectors.SearchInput).First;
        await input.WaitForAsync(new LocatorWaitForOptions { Timeout = SearchTimeoutMs });
        await Task.Delay(SearchReadyDelay);

        await input.FillAsync(shopName);
        await input.PressAsync("Enter");

        // 검색 결과 위에 뜨는 광고 팝업이 클릭을 가리면 자동으로 닫는다
        var popupClose = page.Locator(CatchTableSelectors.PopupCloseButton);
        await page.AddLocatorHandlerAsync(popupClose, async close => await close.ClickAsync());
        try
        {
            return await WaitForShopUrlAsync(page, shopName);
        }
        finally
        {
            // 예약 화면의 닫기 버튼까지 눌리지 않도록 검색이 끝나면 해제한다
            await page.RemoveLocatorHandlerAsync(popupClose);
        }
    }

    /// <summary>
    /// 검색 후 매장 페이지 주소가 나올 때까지 기다린다.
    /// 검색어가 자동완성과 일치하면 지도 화면을 잠깐 거쳐 매장 페이지로 바로 가고,
    /// 아니면 지도 검색 결과에서 업체명이 들어간 첫 번째 매장을 누른다 (주소에 매장 ID가 붙는다).
    /// </summary>
    private async Task<string> WaitForShopUrlAsync(IPage page, string shopName)
    {
        var title = page.Locator(CatchTableSelectors.SearchResultTitle)
            .Filter(new LocatorFilterOptions { HasTextRegex = AllWordsRegex(shopName) })
            .First;
        var shopRefPattern = new Regex(CatchTableSelectors.ShopRefQueryPattern);
        var clicked = false;
        var deadline = DateTime.Now + SearchWaitTime;

        while (DateTime.Now < deadline)
        {
            var url = page.Url;
            if (url.Contains(CatchTableSelectors.ShopPagePattern, StringComparison.Ordinal))
            {
                log("검색어가 매장 이름과 일치해 매장 페이지로 바로 이동했습니다.");
                return url.Split('?')[0];
            }

            var shopRef = shopRefPattern.Match(url);
            if (shopRef.Success)
            {
                return string.Format(CultureInfo.InvariantCulture, CatchTableSelectors.ShopPageUrlFormat, shopRef.Groups[1].Value);
            }

            if (!clicked && url.Contains(CatchTableSelectors.SearchMapPattern, StringComparison.Ordinal) && await title.IsVisibleAsync())
            {
                log($"검색 결과 선택: {await title.InnerTextAsync()}");
                await title.ClickAsync();
                clicked = true;
            }

            await Task.Delay(SearchPollInterval);
        }

        throw new PlaywrightException($"'{shopName}' 검색 결과에서 매장을 찾지 못했습니다. 매장 URL을 직접 입력해 주세요.");
    }

    // 띄어쓰기로 나눈 단어가 모두 들어간 이름을 찾는다 ("웨스틴 스시" → "웨스틴조선서울 스시조")
    private static Regex AllWordsRegex(string shopName) =>
        new("^" + string.Concat(shopName
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => $@"(?=[\s\S]*{Regex.Escape(word)})")));

    private static async Task SelectDateAsync(IPage page, DateOnly date)
    {
        await MoveCalendarToMonthAsync(page, date);

        var days = page.Locator(CatchTableSelectors.SelectableCalendarDay)
            .Filter(new LocatorFilterOptions { HasTextRegex = new Regex($@"^\s*{date.Day}(?!\d)") });
        var count = await days.CountAsync();

        // 앞뒤 달 달력이 화면 밖에 함께 그려져 있어 화면 안에 있는 칸만 누른다
        for (var i = 0; i < count; i++)
        {
            var day = days.Nth(i);
            if (await PageHelpers.IsInViewportAsync(page, day))
            {
                await day.ClickAsync();
                return;
            }
        }

        throw new PlaywrightException($"{date:M월 d일}이 아직 선택할 수 없는 날짜입니다. (오픈 전이거나 휴무)");
    }

    private static async Task MoveCalendarToMonthAsync(IPage page, DateOnly date)
    {
        var target = date.Year * 12 + date.Month;
        for (var i = 0; i < MaxMonthMoves; i++)
        {
            var current = await ReadCalendarMonthAsync(page);
            if (current == target) return;
            if (current > target)
            {
                throw new PlaywrightException($"달력이 이미 {date:yyyy년 M월}을 지나 있습니다.");
            }

            await page.Locator(CatchTableSelectors.NextMonthButton).First.ClickAsync();
        }

        throw new PlaywrightException($"달력에서 {date:yyyy년 M월}을 찾지 못했습니다.");
    }

    // 달력 상단 "2026년 10월"을 (연*12 + 월) 값으로 읽는다
    private static async Task<int> ReadCalendarMonthAsync(IPage page)
    {
        var header = await page.Locator(CatchTableSelectors.CalendarHeader)
            .Filter(new LocatorFilterOptions { HasTextRegex = new Regex(CatchTableSelectors.CalendarHeaderTextPattern) })
            .First.InnerTextAsync();
        var numbers = Regex.Matches(header, @"\d+");
        if (numbers.Count < 2)
        {
            throw new PlaywrightException($"달력 제목을 읽지 못했습니다: {header}");
        }

        return int.Parse(numbers[0].Value, CultureInfo.InvariantCulture) * 12
            + int.Parse(numbers[1].Value, CultureInfo.InvariantCulture);
    }

    private async Task<ILocator?> FindAvailableSlotAsync(IPage page, IReadOnlyList<TimeOnly> times)
    {
        // 날짜/인원 선택 후 슬롯이 그려질 때까지 잠깐 기다리며 확인한다
        var deadline = DateTime.Now + SlotWaitTime;
        do
        {
            foreach (var time in times)
            {
                var slot = await FindSlotAsync(page, time);
                if (slot is null) continue;

                log($"{time:HH:mm} 예약 가능 → 선택합니다.");
                return slot;
            }

            await Task.Delay(SlotPollInterval);
        }
        while (DateTime.Now < deadline);

        return null;
    }

    private static async Task<ILocator?> FindSlotAsync(IPage page, TimeOnly time)
    {
        foreach (var label in TimeLabels(time))
        {
            var slot = page.Locator(CatchTableSelectors.AvailableSlotButton)
                .Filter(new LocatorFilterOptions { HasTextRegex = new Regex($@"^\s*{Regex.Escape(label)}\s*$") })
                .First;
            if (await slot.CountAsync() > 0) return slot;
        }

        return null;
    }

    // 화면에 표시될 수 있는 시간 표기 ("오후 6:00", "18:00")
    private static IEnumerable<string> TimeLabels(TimeOnly time)
    {
        yield return PageHelpers.FormatSlotLabel(time);
        yield return time.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 시간 선택 후 '다음/확인' 버튼을 눌러 예약 정보 화면까지 이동한다. 결제 버튼은 누르지 않는다.
    /// </summary>
    private async Task ClickNextStepsAsync(IPage page)
    {
        for (var step = 0; step < MaxNextSteps; step++)
        {
            var next = page.Locator(CatchTableSelectors.NextButton).First;
            try
            {
                await next.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = NextButtonTimeoutMs });
            }
            catch (TimeoutException)
            {
                await PageHelpers.EnsureLoggedInAsync(page);
                log("더 넘어갈 버튼이 없어 현재 화면에서 멈춥니다.");
                return;
            }

            await PageHelpers.SelectFirstPreOptionAsync(page, log);
            await next.ClickAsync();
            log("다음 단계로 이동했습니다.");
            await page.WaitForLoadStateAsync(LoadState.DOMContentLoaded);
        }
    }

    private IPage RequirePage() =>
        _page is { IsClosed: false } page
            ? page
            : throw new InvalidOperationException("브라우저가 열려 있지 않습니다. 브라우저를 다시 열어 주세요.");

    public async ValueTask DisposeAsync()
    {
        // 멈춘 브라우저는 닫다가 실패할 수 있어, 실패해도 다음에 새로 열 수 있게 상태는 비운다 (예외는 그대로 올린다)
        try
        {
            if (_context is not null)
            {
                await _context.CloseAsync();
            }
        }
        finally
        {
            _playwright?.Dispose();
            _page = null;
            _context = null;
            _playwright = null;
        }
    }
}
