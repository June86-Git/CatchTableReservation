using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// 웨이팅 매장에서 "웨이팅하기"를 눌러 등록까지 진행한다.
/// 흐름: 안내 팝업 닫기 → 방문 인원(성인 수) 맞추기 → 다음 → 테이블 선택 → 다음 → 웨이팅 등록하기
/// </summary>
internal sealed class WaitingFlow(Action<string> log)
{
    private const int MaxSteps = 6;
    private const int MaxCounterClicks = 30;
    private const float InputClickTimeoutMs = 1000;
    private const int MaxBlockedClicks = 10;
    private static readonly TimeSpan StepWaitTime = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StepChangeWaitTime = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DoneWaitTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private static readonly Regex StepButtonRegex = new(CatchTableSelectors.WaitingStepButtonPattern);
    private static readonly Regex NextOnlyRegex = new(@"^\s*다음\s*$");
    private static readonly Regex DoneRegex = new(CatchTableSelectors.WaitingDonePattern);
    private static readonly Regex AgreeAllRegex = new(CatchTableSelectors.AgreeAllPattern);

    // 매장 별칭 → API용 매장 ID 캐시, API를 쓸 수 없는 매장이면 새로고침 방식으로 확인한다
    private (string Alias, string? ShopRef)? _shopRefCache;

    // 한 번의 등록 진행 중 약관 전체 동의를 이미 눌렀는지 (같은 체크박스를 다시 눌러 해제하지 않도록)
    private bool _agreedAll;

    // 한 번의 등록 진행 중 이미 남긴 안내 문구
    private readonly HashSet<string> _loggedMessages = [];

    /// <summary>
    /// 웨이팅이 아직 열리지 않았으면 false, 등록(또는 테스트 모드에서 등록 직전)까지 진행했으면 true.
    /// </summary>
    public async Task<bool> TryRegisterAsync(IPage page, ReservationConfig config)
    {
        // 페이지 전체 새로고침(약 1.5초) 대신 상태 API(약 0.15초)로 먼저 확인하고, 열렸을 때만 새로고침한다
        if (!await IsWaitingOpenByApiAsync(page)) return false;

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });

        var dock = page.Locator(CatchTableSelectors.DockButton).Last;
        await dock.WaitForAsync();
        // 아직 열리지 않은 경우 로그는 감시 간격에 맞춰 ReservationRunner가 남긴다
        if (!await dock.IsEnabledAsync()) return false;

        await dock.ClickAsync();
        log($"'{(await dock.InnerTextAsync()).Trim()}' 버튼을 눌렀습니다.");
        await RunStepsAsync(page, config);
        return true;
    }

    /// <summary>
    /// 상태 API로 웨이팅이 열렸는지 확인한다.
    /// API를 쓸 수 없으면 true를 돌려 기존처럼 새로고침해서 하단 버튼으로 확인하게 한다.
    /// </summary>
    private async Task<bool> IsWaitingOpenByApiAsync(IPage page)
    {
        try
        {
            var shopRef = await GetShopRefAsync(page);
            if (shopRef is null) return true;

            var status = await CatchTableApi.GetWaitingStatusAsync(page, shopRef);
            return status.IsAvailable;
        }
        catch (Exception ex) when (ex is CatchTableApiException or PlaywrightException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log($"웨이팅 상태 API 확인 실패, 이번 회차는 새로고침으로 확인합니다: {ex.Message.Split('\n')[0]}");
            return true;
        }
    }

    private async Task<string?> GetShopRefAsync(IPage page)
    {
        var alias = CatchTableApi.ShopAliasFromUrl(page.Url);
        if (_shopRefCache?.Alias == alias) return _shopRefCache.Value.ShopRef;

        try
        {
            var shopRef = await CatchTableApi.GetShopRefAsync(page, alias);
            _shopRefCache = (alias, shopRef);
            log("웨이팅 상태를 API로 빠르게 확인합니다.");
            return shopRef;
        }
        catch (CatchTableApiException ex)
        {
            // 매장 ID를 못 구하면 이 매장은 계속 새로고침 방식으로 확인한다
            _shopRefCache = (alias, null);
            log($"매장 ID를 구하지 못해 새로고침 방식으로 확인합니다: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 단계마다 입력값을 맞춘 뒤 '다음'을 누르고, 마지막 등록 버튼을 누른다.
    /// 테스트 모드에서는 '다음' 외의 버튼(등록/확인 등)을 누르기 직전에 멈춘다.
    /// </summary>
    private async Task RunStepsAsync(IPage page, ReservationConfig config)
    {
        _agreedAll = false;
        _loggedMessages.Clear();
        var blockedClicks = 0;
        for (var step = 0; step < MaxSteps; step++)
        {
            var button = await WaitForStepButtonAsync(page, config);
            if (button is null)
            {
                log("다음에 누를 버튼을 찾지 못했습니다. 브라우저 화면을 확인해 주세요.");
                return;
            }

            var text = (await button.InnerTextAsync()).Trim();
            if (NextOnlyRegex.IsMatch(text))
            {
                var header = await ReadHeaderAsync(page);
                // 그 사이 팝업이 떠서 클릭이 막히면 팝업을 닫고 같은 단계를 다시 시도한다
                if (!await TryClickAsync(button))
                {
                    if (++blockedClicks > MaxBlockedClicks)
                    {
                        throw new PlaywrightException("'다음' 버튼 클릭이 계속 막힙니다. 화면을 확인해 주세요.");
                    }

                    step--;
                    continue;
                }

                log($"'다음' 버튼을 눌렀습니다. ({header})");
                await WaitForStepChangeAsync(page, header);
                continue;
            }

            if (config.WaitingDryRun)
            {
                log($"[테스트] '{text}' 버튼 직전에서 멈춥니다. 실제로 등록되지 않았습니다.");
                return;
            }

            await button.ClickAsync();
            log($"'{text}' 버튼을 눌렀습니다.");
            if (await WaitForDoneAsync(page, text))
            {
                log("웨이팅 등록이 완료된 것으로 보입니다. 캐치테이블 앱에서 꼭 확인해 주세요.");
                return;
            }
        }

        log("자동 진행 단계를 모두 마쳤습니다. 브라우저 화면을 확인해 주세요.");
    }

    /// <summary>
    /// 현재 화면을 준비(팝업 닫기, 인원/테이블 맞추기)하고 누를 버튼이 나올 때까지 기다린다.
    /// </summary>
    private async Task<ILocator?> WaitForStepButtonAsync(IPage page, ReservationConfig config)
    {
        var deadline = DateTime.Now + StepWaitTime;
        do
        {
            await PageHelpers.EnsureLoggedInAsync(page);
            await CloseNoticePopupsAsync(page);

            // 인원이 아직 안 맞춰졌으면(팝업에 클릭이 막힌 경우 등) '다음'을 누르지 않고 다시 시도한다
            if (await PrepareInputsAsync(page, config))
            {
                if (!_agreedAll) _agreedAll = await TryAgreeAllAsync(page);
                await CheckConsentBoxesAsync(page);

                var button = await FindStepButtonAsync(page);
                if (button is not null) return button;
            }

            await Task.Delay(PollInterval);
        }
        while (DateTime.Now < deadline);

        return null;
    }

    /// <summary>
    /// 인원/테이블을 맞춘다. 안내 팝업이 늦게 떠서 클릭이 막히면 false를 돌려 다음 확인 때 다시 시도하게 한다.
    /// </summary>
    private async Task<bool> PrepareInputsAsync(IPage page, ReservationConfig config)
    {
        try
        {
            if (!await AdjustPartyCountsAsync(page, config)) return false;
            await SelectWaitingTableAsync(page);
            await PageHelpers.TrySelectPartySizeAsync(page, config.PartySize);
            await PageHelpers.SelectFirstPreOptionAsync(page, log);
            return true;
        }
        catch (TimeoutException)
        {
            log("화면이 팝업에 가려 클릭하지 못했습니다. 팝업을 닫고 다시 시도합니다.");
            return false;
        }
    }

    /// <summary>
    /// 웨이팅 페이지에 들어가면 뜨는 안내 팝업(도착인증 등)을 닫는다. 문구가 있는 버튼은 누르지 않는다.
    /// </summary>
    private async Task CloseNoticePopupsAsync(IPage page)
    {
        var buttons = page.Locator(CatchTableSelectors.NoticePopupButton);
        var count = await buttons.CountAsync();
        for (var i = 0; i < count; i++)
        {
            var button = buttons.Nth(i);
            if ((await button.InnerTextAsync()).Trim().Length > 0) continue;

            // 팝업이 뜨는 애니메이션 중이면 클릭이 막힐 수 있어 다음 확인 때 다시 시도한다
            if (await TryClickAsync(button)) log("안내 팝업을 닫았습니다.");
            return;
        }
    }

    /// <summary>
    /// 짧은 시간 안에 클릭을 시도한다. 팝업에 가려지거나 움직이는 중이라 막히면 false.
    /// </summary>
    private async Task<bool> TryClickAsync(ILocator button)
    {
        try
        {
            await button.ClickAsync(new LocatorClickOptions { Timeout = InputClickTimeoutMs });
            return true;
        }
        catch (TimeoutException)
        {
            log("클릭이 잠시 막혀 다시 시도합니다.");
            return false;
        }
    }

    /// <summary>
    /// 방문 인원 화면의 성인/유아/유아용 의자 수를 −/+ 버튼으로 맞춘다. 인원 화면이 아니면 아무것도 하지 않는다.
    /// - 유아 칸이 있으면: 성인, 유아를 각각 맞추고, 의자 칸이 있으면 의자도 맞춘다 (의자를 못 넣으면 성인+유아만으로 진행)
    /// - 유아 칸이 없으면: 첫 칸(성인/인원)에 성인 + 유아 수를 넣는다
    /// 의자는 유아 수만큼만 늘릴 수 있어서 성인 → 유아 → 의자 순서로 맞춘다.
    /// </summary>
    private async Task<bool> AdjustPartyCountsAsync(IPage page, ReservationConfig config)
    {
        var counters = await ReadCountersAsync(page);
        if (counters.Count == 0) return true;

        var adult = counters.FirstOrDefault(c => c.Label == "성인").Counter ?? counters[0].Counter;
        var infant = counters.FirstOrDefault(c => c.Label == "유아").Counter;
        var chair = counters.FirstOrDefault(c => c.Label.Contains("의자", StringComparison.Ordinal)).Counter;

        if (infant is null)
        {
            if (config.Infants > 0) LogOnce($"유아 칸이 없어 인원을 성인+유아 {config.PartySize}명으로 입력합니다.");
            if (config.HighChairs > 0) LogOnce($"유아용 의자 칸이 없어 의자 {config.HighChairs}개는 입력하지 못했습니다. 매장에 의자를 직접 요청해 주세요.");
            return await SetCounterAsync(adult, config.PartySize, "인원");
        }

        if (!await SetCounterAsync(adult, config.Adults, "성인")) return false;
        if (!await SetCounterAsync(infant, config.Infants, "유아")) return false;
        if (config.HighChairs == 0) return true;

        if (chair is null || !await TrySetChairsAsync(chair, config.HighChairs))
        {
            LogOnce($"유아용 의자를 {config.HighChairs}개로 설정할 수 없어 성인+유아만 입력하고 진행합니다. 매장에 의자를 직접 요청해 주세요.");
        }

        return true;
    }

    /// <summary>화면의 인원 조절 칸과 그 줄의 이름을 읽는다.</summary>
    private static async Task<List<(string Label, ILocator Counter)>> ReadCountersAsync(IPage page)
    {
        var counters = page.Locator(CatchTableSelectors.AnyCounter);
        var count = await counters.CountAsync();
        var result = new List<(string Label, ILocator Counter)>();
        for (var i = 0; i < count; i++)
        {
            var counter = counters.Nth(i);
            result.Add((await counter.EvaluateAsync<string>(CatchTableSelectors.CounterLabelScript), counter));
        }

        return result;
    }

    /// <summary>
    /// 조절 칸을 목표 값으로 맞춘다. 버튼이 막혀 목표에 못 가면 예외를 던진다 (성인/유아는 꼭 맞아야 한다).
    /// </summary>
    private async Task<bool> SetCounterAsync(ILocator counter, int target, string name)
    {
        var result = await StepCounterAsync(counter, target);
        if (result is null)
        {
            throw new PlaywrightException($"{name} 수를 {target}명으로 맞출 수 없습니다. (매장 허용 범위를 확인해 주세요)");
        }

        if (result.Value) log($"{name} {target}명으로 맞췄습니다.");
        return true;
    }

    /// <summary>
    /// 유아용 의자를 맞춘다. 매장이 막아 두어 못 맞추면 0개로 되돌리고 false.
    /// </summary>
    private async Task<bool> TrySetChairsAsync(ILocator counter, int target)
    {
        var result = await StepCounterAsync(counter, target);
        if (result is null)
        {
            await StepCounterAsync(counter, 0);
            return false;
        }

        if (result.Value) log($"유아용 의자 {target}개로 맞췄습니다.");
        return true;
    }

    /// <summary>
    /// −/+ 버튼을 눌러 목표 값으로 맞춘다. 바꿨으면 true, 이미 맞았으면 false, 버튼이 막혀 못 맞추면 null.
    /// </summary>
    private static async Task<bool?> StepCounterAsync(ILocator counter, int target)
    {
        var input = counter.Locator("input");
        for (var i = 0; i < MaxCounterClicks; i++)
        {
            var current = int.Parse(await input.InputValueAsync(), CultureInfo.InvariantCulture);
            if (current == target) return i > 0;

            var button = counter.Locator(current < target ? "button.plus" : "button.minus");
            if (!await button.IsEnabledAsync()) return null;

            // 팝업에 가려지면 오래 기다리지 않고 PrepareInputsAsync에서 다시 시도하게 한다
            await button.ClickAsync(new LocatorClickOptions { Timeout = InputClickTimeoutMs });
        }

        return null;
    }

    // 화면이 준비될 때까지 같은 확인을 반복하므로 같은 안내는 한 번만 남긴다
    private void LogOnce(string message)
    {
        if (_loggedMessages.Add(message)) log(message);
    }

    /// <summary>
    /// 테이블 타입이 선택되어 있지 않으면 선택 가능한 첫 번째 테이블을 고른다. (보통 인원에 맞는 것이 미리 선택된다)
    /// </summary>
    private async Task SelectWaitingTableAsync(IPage page)
    {
        var radios = page.Locator(CatchTableSelectors.WaitingTableRadio);
        if (await radios.CountAsync() == 0) return;
        if (await page.Locator($"{CatchTableSelectors.WaitingTableRadio}:checked").CountAsync() > 0) return;

        var label = page.Locator(CatchTableSelectors.WaitingTableEnabledLabel).First;
        if (await label.CountAsync() == 0)
        {
            throw new PlaywrightException("선택 가능한 테이블이 없습니다. (인원수에 맞는 테이블이 없을 수 있습니다)");
        }

        await label.ClickAsync(new LocatorClickOptions { Timeout = InputClickTimeoutMs });
        log($"테이블 선택: {NormalizeSpaces(await label.InnerTextAsync())}");
    }

    /// <summary>
    /// 확인 팝업의 동의 체크박스("위 내용에 동의합니다." 등)를 체크한다. 체크해야 팝업의 등록 버튼이 켜진다.
    /// </summary>
    private async Task CheckConsentBoxesAsync(IPage page)
    {
        var label = page.Locator(CatchTableSelectors.UncheckedConsentLabel).First;
        if (await label.CountAsync() == 0) return;

        // 체크하고 나면 '체크 안 된' 라벨 조건에 더 이상 맞지 않으므로 문구를 먼저 읽는다
        var text = NormalizeSpaces(await label.InnerTextAsync());
        if (await TryClickAsync(label)) log($"동의 체크: {text}");
    }

    /// <summary>
    /// 화면에 보이는 진행 버튼 중 가장 나중에 뜬 것(DOM 뒤쪽)을 고른다. 하단 고정 영역의 버튼은 제외한다.
    /// 확인 팝업이 떠 있으면 팝업 안의 버튼만 본다 (뒤에 가려진 페이지 버튼은 눌리지 않는다).
    /// </summary>
    private static async Task<ILocator?> FindStepButtonAsync(IPage page)
    {
        var dialog = page.Locator(CatchTableSelectors.VisibleDialog).Last;
        var scope = await dialog.CountAsync() > 0 ? dialog.Locator("button:visible") : page.Locator("button:visible");
        var buttons = scope.Filter(new LocatorFilterOptions { HasTextRegex = StepButtonRegex });
        var count = await buttons.CountAsync();
        for (var i = count - 1; i >= 0; i--)
        {
            var button = buttons.Nth(i);
            if (!await button.IsEnabledAsync()) continue;
            if (await button.EvaluateAsync<bool>("el => !!el.closest('#dock')")) continue;
            return button;
        }

        return null;
    }

    private async Task<bool> TryAgreeAllAsync(IPage page)
    {
        var agree = page.Locator("label:visible, button:visible, [role=checkbox]:visible")
            .Filter(new LocatorFilterOptions { HasTextRegex = AgreeAllRegex })
            .First;
        if (await agree.CountAsync() == 0) return false;

        await agree.ClickAsync();
        log("약관 전체 동의를 눌렀습니다.");
        return true;
    }

    private static async Task<string> ReadHeaderAsync(IPage page)
    {
        var header = page.Locator(CatchTableSelectors.PageHeader).First;
        return await header.CountAsync() > 0 ? NormalizeSpaces(await header.InnerTextAsync()) : "";
    }

    // '다음'을 누른 뒤 화면 제목이 바뀔 때까지 잠깐 기다린다 (같은 버튼을 두 번 누르지 않도록)
    private static async Task WaitForStepChangeAsync(IPage page, string headerBefore)
    {
        var deadline = DateTime.Now + StepChangeWaitTime;
        while (DateTime.Now < deadline && await ReadHeaderAsync(page) == headerBefore)
        {
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>
    /// 등록 버튼을 누른 뒤 완료 화면(완료 문구, 페이지 이동, 등록 버튼 사라짐)이 나오는지 기다린다.
    /// 완료 대신 확인 팝업(동의 체크 후 한 번 더 등록)이 뜨면 바로 false를 돌려 다음 단계로 진행하게 한다.
    /// </summary>
    private static async Task<bool> WaitForDoneAsync(IPage page, string finalButtonText)
    {
        var urlBefore = page.Url;
        var deadline = DateTime.Now + DoneWaitTime;
        do
        {
            if (page.Url != urlBefore) return true;

            var body = await page.Locator("body").InnerTextAsync();
            if (DoneRegex.IsMatch(body)) return true;
            if (await page.Locator(CatchTableSelectors.VisibleDialog).CountAsync() > 0) return false;
            if (!body.Contains(finalButtonText, StringComparison.Ordinal)) return true;

            await Task.Delay(PollInterval);
        }
        while (DateTime.Now < deadline);

        return false;
    }

    private static string NormalizeSpaces(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();
}
