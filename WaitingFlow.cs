using System.Globalization;
using System.Text.Json;
using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// 웨이팅 매장에서 웨이팅 상태를 확인하고, 열렸으면 하단 버튼을 눌러 등록까지 진행한다.
/// 하단 버튼을 누른 뒤의 단계(팝업, 인원, 테이블, 동의, 등록)는 매장마다 달라서 ScreenStepper가 화면을 보고 판단한다.
/// 인원은 설정값으로 맞춰야 해서 이 클래스가 맡는다.
/// </summary>
internal sealed class WaitingFlow(Action<string> log)
{
    private const int MaxCounterClicks = 30;
    private const float InputClickTimeoutMs = 1000;
    private const int MaxDockAttempts = 3;

    private readonly ScreenStepper _stepper = new(log, new Diagnostics(log));

    // 매장 별칭 → API용 매장 ID 캐시, API를 쓸 수 없는 매장이면 새로고침 방식으로 확인한다
    private (string Alias, string? ShopRef)? _shopRefCache;

    // 마지막으로 본 매장 페이지의 별칭 (진행 화면에서 실패했을 때 돌아갈 곳)
    private string? _shopAlias;

    // 한 번의 등록 진행 중 이미 남긴 안내 문구
    private readonly HashSet<string> _loggedMessages = [];

    /// <summary>
    /// 웨이팅이 아직 열리지 않았으면 false, 등록(또는 테스트 모드에서 등록 직전)까지 진행했으면 true.
    /// 등록을 확인하지 못하면 예외를 던진다 (ScreenStepper.RunAsync 참고).
    /// </summary>
    public async Task<bool> TryRegisterAsync(IPage page, ReservationConfig config)
    {
        // 지난 회차가 웨이팅 진행 화면(/waiting 등)에서 실패했으면 매장 페이지로 돌아가 처음부터 시도한다
        await ReturnToShopPageAsync(page);

        // 페이지 전체 새로고침(약 1.5초) 대신 상태 API(약 0.15초)로 먼저 확인하고, 열렸을 때만 새로고침한다
        if (!await IsWaitingOpenByApiAsync(page)) return false;

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });

        var dock = page.Locator(CatchTableSelectors.DockButton).Last;
        await dock.WaitForAsync();
        // 아직 열리지 않은 경우 로그는 감시 간격에 맞춰 ReservationRunner가 남긴다
        if (!await dock.IsEnabledAsync()) return false;

        // 누르면 웨이팅 페이지로 넘어가 버튼이 사라지므로 문구를 먼저 읽는다
        var dockText = (await dock.InnerTextAsync()).Trim();
        await ClickDockAsync(page, dock);
        log($"'{dockText}' 버튼을 눌렀습니다.");

        _loggedMessages.Clear();
        await _stepper.RunAsync(page, config.WaitingDryRun, () => PrepareInputsAsync(page, config), () => IsRegisteredByApiAsync(page));
        return true;
    }

    /// <summary>
    /// 내 웨이팅 목록 API로 이 매장에 등록되어 있는지 확인한다. 매장 ID를 모르거나 API가 실패하면 null (판단 불가).
    /// </summary>
    private async Task<bool?> IsRegisteredByApiAsync(IPage page)
    {
        var shopRef = _shopRefCache?.ShopRef;
        if (shopRef is null)
        {
            log("매장 ID를 몰라 등록 여부를 API로 확인할 수 없습니다.");
            return null;
        }

        try
        {
            return await CatchTableApi.HasActiveWaitingAsync(page, shopRef);
        }
        catch (Exception ex) when (ex is CatchTableApiException or PlaywrightException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log($"내 웨이팅 목록 API 확인 실패: {ex.Message.Split('\n')[0]}");
            return null;
        }
    }

    /// <summary>
    /// 하단 버튼을 누른다. 매장 페이지의 광고·안내 팝업에 가려 막히면 팝업을 닫고 다시 누른다.
    /// </summary>
    private async Task ClickDockAsync(IPage page, ILocator dock)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await dock.ClickAsync(new LocatorClickOptions { Timeout = InputClickTimeoutMs });
                return;
            }
            catch (TimeoutException) when (attempt < MaxDockAttempts)
            {
                log("하단 버튼이 가려져 있어 팝업을 닫고 다시 누릅니다.");
                await _stepper.DismissOverlayAsync(page);
            }
        }
    }

    /// <summary>
    /// 현재 화면이 매장 페이지(/ct/shop/{별칭})가 아니면 마지막으로 본 매장 페이지로 이동한다.
    /// </summary>
    private async Task ReturnToShopPageAsync(IPage page)
    {
        var path = new Uri(page.Url).AbsolutePath.TrimEnd('/');
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // ["ct", "shop", 별칭]이면 매장 페이지
        if (segments.Length == 3 && path.StartsWith(CatchTableSelectors.ShopPagePattern, StringComparison.Ordinal))
        {
            _shopAlias = segments[2];
            return;
        }

        if (_shopAlias is null)
        {
            throw new PlaywrightException($"매장 페이지가 아니라 웨이팅을 확인할 수 없습니다: {page.Url}");
        }

        log("매장 페이지로 돌아가 처음부터 다시 시도합니다.");
        var shopUrl = string.Format(CultureInfo.InvariantCulture, CatchTableSelectors.ShopPageUrlFormat, _shopAlias);
        await page.GotoAsync(shopUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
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
    /// 인원을 설정값으로 맞춘다. 팝업에 가려 클릭이 막히면 false를 돌려 ScreenStepper가 팝업부터 처리하게 한다.
    /// </summary>
    private async Task<bool> PrepareInputsAsync(IPage page, ReservationConfig config)
    {
        try
        {
            if (!await AdjustPartyCountsAsync(page, config)) return false;
            await PageHelpers.TrySelectPartySizeAsync(page, config.PartySize);
            return true;
        }
        catch (TimeoutException)
        {
            log("인원 입력 칸이 가려져 클릭하지 못했습니다. 화면을 다시 확인합니다.");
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
}
