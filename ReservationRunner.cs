using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// 시간 동기화 → 매장 유형 판단 → 사전 준비 → 감시 시작 대기 → 감시 구간 동안 예약/웨이팅 시도 순서로 전체 흐름을 진행한다.
/// </summary>
public sealed class ReservationRunner(CatchTableBot bot, ServerTimeSync timeSync, Action<string> log)
{
    // 감시 시작 이 시간 전에 시간을 다시 맞추고 매장 페이지로 이동한다
    private static readonly TimeSpan PrepareLead = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FastInterval = TimeSpan.FromMilliseconds(500);
    // 범위 감시에서 예상 시각 앞뒤로 이 시간 동안은 빠르게 확인한다
    private static readonly TimeSpan FastWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SlowLogInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxSleep = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SpinThreshold = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SpinDelay = TimeSpan.FromMilliseconds(5);

    /// <summary>
    /// 감시 구간. FastFrom~FastTo 사이는 빠르게, 나머지는 느린 간격으로 확인한다.
    /// </summary>
    private sealed record WatchWindow(DateTime Start, DateTime End, DateTime FastFrom, DateTime FastTo);

    /// <summary>
    /// 예약은 결제 직전 화면까지, 웨이팅은 등록까지 진행하면 true를 반환한다.
    /// </summary>
    public async Task<bool> RunAsync(ReservationConfig config, CancellationToken ct)
    {
        await SyncTimeAsync(ct);
        var window = BuildWindow(config);
        if (timeSync.Now >= window.End)
        {
            throw new InvalidOperationException($"감시 종료 시각({window.End:yyyy-MM-dd HH:mm:ss})이 이미 지났습니다. 시간을 다시 확인해 주세요.");
        }

        await bot.OpenBrowserAsync();

        // 오픈 직전에 판단하면 잘못됐을 때 손쓸 시간이 없어서 시작하자마자 매장 유형을 확인한다
        log("매장 페이지를 열어 예약/웨이팅 여부를 확인합니다.");
        await bot.GoToShopAsync(config.ShopName, config.ShopUrl);
        var shopType = DecideShopType(await bot.ReadShopSectionsAsync(), config);
        log(shopType == ShopType.Reservation ? "예약 매장으로 판단했습니다." : "웨이팅 매장으로 판단했습니다.");
        LogWindow(window, config);

        await WaitUntilAsync(window.Start - PrepareLead, "사전 준비", ct);
        if (timeSync.Now < window.Start)
        {
            await SyncTimeAsync(ct);
            log("매장 페이지를 다시 엽니다.");
            await bot.OpenBrowserAsync();
            await bot.GoToShopAsync(config.ShopName, config.ShopUrl);
        }

        await WaitUntilAsync(window.Start, "감시 시작", ct);
        log("감시를 시작합니다.");
        return await WatchAsync(config, shopType, window, ct);
    }

    /// <summary>
    /// 감시 방식별 입력값을 감시 구간으로 바꾼다.
    /// </summary>
    private WatchWindow BuildWindow(ReservationConfig config)
    {
        var now = timeSync.Now;
        switch (config.WatchMode)
        {
            case WatchMode.FixedTime:
                // 오픈 시각이 이미 지났으면 지금부터 재시도 시간만큼 시도한다
                var fixedStart = Max(config.OpenTime, now);
                var fixedEnd = fixedStart.AddSeconds(config.RetrySeconds);
                return new WatchWindow(fixedStart, fixedEnd, fixedStart, fixedEnd);

            case WatchMode.Range:
                var range = TimeSpan.FromMinutes(config.RangeMinutes);
                return new WatchWindow(
                    config.OpenTime - range, config.OpenTime + range,
                    config.OpenTime - FastWindow, config.OpenTime + FastWindow);

            case WatchMode.Continuous:
                // 빠르게 확인하는 구간 없이 처음부터 끝까지 느린 간격으로 확인한다
                return new WatchWindow(now, config.EndTime, DateTime.MaxValue, DateTime.MaxValue);

            default:
                throw new InvalidOperationException($"알 수 없는 감시 방식입니다: {config.WatchMode}");
        }
    }

    private void LogWindow(WatchWindow window, ReservationConfig config)
    {
        var detail = config.WatchMode switch
        {
            WatchMode.FixedTime => $"{FastInterval.TotalSeconds}초 간격",
            WatchMode.Range => $"{window.FastFrom:HH:mm:ss}~{window.FastTo:HH:mm:ss}은 {FastInterval.TotalSeconds}초, 그 외 {config.PollSeconds}초 간격",
            _ => $"{config.PollSeconds}초 간격",
        };
        log($"감시 구간: {window.Start:MM-dd HH:mm:ss} ~ {window.End:MM-dd HH:mm:ss} ({detail})");
    }

    /// <summary>
    /// 예약/웨이팅이 둘 다 있으면 희망 시간 입력 여부로 정한다. 정할 수 없으면 예외를 던진다.
    /// </summary>
    private static ShopType DecideShopType((bool HasReservation, bool HasWaiting) sections, ReservationConfig config)
    {
        var hasTimes = config.PreferredTimes.Count > 0;
        return sections switch
        {
            (true, true) => hasTimes ? ShopType.Reservation : ShopType.Waiting,
            (true, false) when hasTimes => ShopType.Reservation,
            (true, false) => throw new InvalidOperationException("예약 매장입니다. 희망 시간을 입력해 주세요."),
            (false, true) => ShopType.Waiting,
            _ => throw new InvalidOperationException("예약/웨이팅을 받지 않는 매장입니다."),
        };
    }

    /// <summary>
    /// 서버 시간과 동기화한다. 실패하면 마지막으로 구한 오차를 그대로 쓴다.
    /// </summary>
    public async Task SyncTimeAsync(CancellationToken ct)
    {
        try
        {
            var offset = await timeSync.SyncAsync(ct);
            log($"서버 시간 동기화 완료 (서버가 PC보다 {offset.TotalMilliseconds:+0;-0;0}ms)");
        }
        catch (Exception ex) when ((ex is HttpRequestException or InvalidOperationException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            log($"서버 시간 동기화 실패, 기존 오차({timeSync.Offset.TotalMilliseconds:+0;-0;0}ms)를 사용합니다: {ex.Message}");
        }
    }

    private async Task WaitUntilAsync(DateTime target, string label, CancellationToken ct)
    {
        if (timeSync.Now >= target) return;
        log($"{label} 시각({target:yyyy-MM-dd HH:mm:ss})까지 대기합니다.");

        while (true)
        {
            var remaining = target - timeSync.Now;
            if (remaining <= TimeSpan.Zero) return;

            // 멀리 있을 땐 길게 자고, 2초 안쪽부터는 짧게 끊어서 정확히 맞춘다
            var delay = remaining > SpinThreshold
                ? Min(remaining - TimeSpan.FromSeconds(1), MaxSleep)
                : SpinDelay;
            await Task.Delay(delay, ct);
        }
    }

    /// <summary>
    /// 감시 구간이 끝날 때까지 시도한다. 빠른 구간은 0.5초, 그 외는 설정한 간격으로 확인한다.
    /// </summary>
    private async Task<bool> WatchAsync(ReservationConfig config, ShopType shopType, WatchWindow window, CancellationToken ct)
    {
        var lastSlowLog = DateTime.MinValue;
        for (var attempt = 1; timeSync.Now < window.End; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var now = timeSync.Now;
            var fast = now >= window.FastFrom && now <= window.FastTo;
            try
            {
                await RecoverBrowserAsync(config);
                if (await TryOnceAsync(config, shopType)) return true;

                // 느린 구간은 몇 시간씩 돌 수 있어 로그를 1분에 한 번만 남긴다
                if (fast || now - lastSlowLog >= SlowLogInterval)
                {
                    log($"[{attempt}회차] {(shopType == ShopType.Reservation ? "예약 가능한 희망 시간이 없습니다." : "웨이팅이 아직 열리지 않았습니다.")}");
                    lastSlowLog = now;
                }
            }
            // Playwright는 요소를 기다리다 시간이 초과되면 PlaywrightException이 아닌 TimeoutException을 던진다
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
            {
                log($"[{attempt}회차] 화면 조작 실패: {FirstLine(ex.Message)}");
            }

            await Task.Delay(fast ? FastInterval : TimeSpan.FromSeconds(config.PollSeconds), ct);
        }

        return false;
    }

    /// <summary>
    /// 감시 중 브라우저가 닫혔거나 탭이 멈췄으면 다시 열고 매장 페이지로 이동한다.
    /// </summary>
    private async Task RecoverBrowserAsync(ReservationConfig config)
    {
        if (bot.IsOpen) return;

        log("브라우저가 닫혔거나 멈춰 다시 엽니다.");
        await bot.OpenBrowserAsync();
        await bot.GoToShopAsync(config.ShopName, config.ShopUrl);
    }

    private Task<bool> TryOnceAsync(ReservationConfig config, ShopType shopType) =>
        shopType == ShopType.Reservation
            ? bot.TryReserveAsync(config)
            : bot.TryRegisterWaitingAsync(config);

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static string FirstLine(string message) =>
        message.Split('\n', 2)[0].Trim();
}
