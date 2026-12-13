using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// 정해진 순서 없이 "지금 화면을 읽고 → 할 일 하나를 한다"를 반복해 등록까지 진행한다.
/// 매장마다 다른 팝업/단계에 대응하기 위해 버튼·팝업의 문구(CatchTableSelectors)로 판단한다.
/// 우선순위: 팝업(동의 체크 → 선택 → 등록/다음 → 닫기) → 입력(인원, 선택지, 동의) → 진행 버튼.
/// </summary>
internal sealed class ScreenStepper(Action<string> log, Diagnostics diagnostics)
{
    private const float ClickTimeoutMs = 1000;
    private const int MaxSameAction = 3;
    private const int MaxSamePopup = 3;
    // 페이지 등록 버튼 → 확인 팝업 등록 버튼 → 등록 확인 질문 [확인]까지
    private const int MaxRegisterClicks = 3;
    private static readonly TimeSpan MaxRunTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StuckTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ChangeWaitTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DoneWaitTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan RegisterRecheckDelay = TimeSpan.FromSeconds(1);

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex RegisterRegex = new(CatchTableSelectors.RegisterButtonPattern, Options);
    private static readonly Regex NextRegex = new(CatchTableSelectors.NextStepButtonPattern, Options);
    private static readonly Regex ConfirmRegex = new(CatchTableSelectors.ConfirmButtonPattern, Options);
    private static readonly Regex DismissRegex = new(CatchTableSelectors.DismissButtonPattern, Options);
    private static readonly Regex CancelRegex = new(CatchTableSelectors.CancelButtonPattern, Options);
    private static readonly Regex DangerRegex = new(CatchTableSelectors.DangerButtonPattern, Options);
    private static readonly Regex RegisterQuestionRegex = new(CatchTableSelectors.RegisterQuestionPattern, Options);
    private static readonly Regex ErrorPopupRegex = new(CatchTableSelectors.ErrorPopupPattern, Options);
    private static readonly Regex RetryablePopupRegex = new(CatchTableSelectors.RetryablePopupPattern, Options);
    private static readonly Regex AgreeAllRegex = new(CatchTableSelectors.AgreeAllPattern, Options);
    private static readonly Regex ConsentRegex = new(CatchTableSelectors.ConsentPattern, Options);
    private static readonly Regex OptionalConsentRegex = new(CatchTableSelectors.OptionalConsentPattern, Options);
    private static readonly Regex DoneRegex = new(CatchTableSelectors.WaitingDonePattern, Options);

    // 화면 스캔에서 '진행 버튼'으로 볼 문구 (팝업에 가려졌는지 확인할 대상)
    private static readonly string ProgressPattern =
        $"(?:{CatchTableSelectors.RegisterButtonPattern})|(?:{CatchTableSelectors.NextStepButtonPattern})|(?:{CatchTableSelectors.ConfirmButtonPattern})";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly HashSet<string> _loggedMessages = [];

    // 첫 등록 버튼을 누르기 직전의 화면 (완료 여부 비교 기준)
    private (string Path, int DoneCount)? _doneBaseline;

    // 마지막으로 본 팝업 문구 (실패 사유에 함께 남긴다)
    private string? _lastPopup;

    private enum ActionKind { Wait, Check, Select, Next, Register, Dismiss }

    private sealed record StepAction(ActionKind Kind, string? TargetId, string Label);

    // Blocked: 클릭이 막혀 누르지 못함, Clicked: 눌렀지만 아직 완료 아님, Done: 완료 확인
    private enum RegisterResult { Blocked, Clicked, Done }

    /// <summary>
    /// 등록까지 진행한다. 테스트 모드는 등록 버튼 직전에서 멈춘다.
    /// prepareInputs: 인원 등 설정값으로 맞춰야 하는 입력을 처리한다. 클릭이 막혀 못 맞췄으면 false.
    /// checkRegistered: 이 매장에 웨이팅이 등록되어 있는지 API로 확인한다 (확인할 수 없으면 null).
    /// 등록을 확인하지 못하면 예외를 던진다. 등록 버튼을 누르기 전이면 PlaywrightException으로 다시 시도한다.
    /// 누른 뒤면 API로 등록 여부를 확인해, 등록됐으면 완료, 안 됐으면 PlaywrightException으로 다시 시도,
    /// 확인할 수 없으면 중복 등록을 막기 위해 InvalidOperationException으로 멈춘다.
    /// </summary>
    public async Task RunAsync(IPage page, bool dryRun, Func<Task<bool>> prepareInputs, Func<Task<bool?>> checkRegistered)
    {
        try
        {
            await RunStepsAsync(page, dryRun, prepareInputs);
        }
        catch (RegisterUnconfirmedException ex)
        {
            await ResolveUnconfirmedAsync(ex.Reason, checkRegistered);
        }
    }

    /// <summary>
    /// 등록 버튼을 누른 뒤 화면으로 결과를 알 수 없을 때 API로 등록 여부를 확인한다.
    /// 등록 직후에는 목록에 늦게 반영될 수 있어, 등록 안 됨은 잠시 뒤 한 번 더 확인한다.
    /// </summary>
    private async Task ResolveUnconfirmedAsync(string reason, Func<Task<bool?>> checkRegistered)
    {
        log("화면으로 등록 여부를 알 수 없어 내 웨이팅 목록을 API로 확인합니다.");
        var registered = await checkRegistered();
        if (registered == false)
        {
            await Task.Delay(RegisterRecheckDelay);
            registered = await checkRegistered();
        }

        switch (registered)
        {
            case true:
                log("내 웨이팅 목록에서 이 매장의 웨이팅을 확인했습니다.");
                LogDone();
                return;
            case false:
                throw new PlaywrightException($"{reason} 내 웨이팅 목록에 등록되지 않은 것을 확인했습니다. 팝업을 닫고 매장 페이지로 돌아가 다시 시도합니다.");
            default:
                throw new InvalidOperationException($"{reason} 등록 버튼은 눌렀으므로 중복 등록을 막기 위해 멈춥니다. 캐치테이블 앱과 브라우저 화면에서 등록 여부를 확인해 주세요.");
        }
    }

    private async Task RunStepsAsync(IPage page, bool dryRun, Func<Task<bool>> prepareInputs)
    {
        _loggedMessages.Clear();
        (_doneBaseline, _lastPopup) = (null, null);
        var actionCounts = new Dictionary<string, int>();
        var popupCounts = new Dictionary<string, int>();
        var pageRegisterLabels = new HashSet<string>();
        var registerClicks = 0;
        var popupRegisterClicks = 0;
        // 페이지의 등록 버튼이 확인 팝업만 여는 매장인지 (그렇다면 팝업 등록 전까지는 다시 눌러도 등록되지 않는다)
        var pageRegisterOpensPopup = false;
        var deadline = DateTime.Now + MaxRunTime;
        var lastFingerprint = "";
        var lastChange = DateTime.Now;
        var escaped = false;

        while (DateTime.Now < deadline)
        {
            await PageHelpers.EnsureLoggedInAsync(page);
            var screen = await ScanAsync(page);
            if (IsDone(screen))
            {
                LogDone();
                return;
            }

            // 만료 등 등록되지 않은 것이 분명한 오류 팝업은 매장 페이지로 돌아가(팝업도 함께 닫힘) 처음부터 다시 시도한다
            if (screen.Overlay is { } retryable && RetryablePopupRegex.IsMatch(retryable.Text))
            {
                LogPopup(retryable.Text);
                throw await FailAsync(page, $"다시 시도해야 하는 오류 팝업입니다: {retryable.Text}", clickedRegister: false);
            }

            var fingerprint = Fingerprint(screen);
            if (fingerprint != lastFingerprint)
            {
                (lastFingerprint, lastChange, escaped) = (fingerprint, DateTime.Now, false);
            }

            var action = await DecideAsync(screen, prepareInputs);
            if (action.Kind == ActionKind.Wait)
            {
                if (DateTime.Now - lastChange < StuckTime)
                {
                    await Task.Delay(PollInterval);
                    continue;
                }

                // 닫을 버튼이 없는 팝업은 Esc로 한 번 닫아 본다
                if (screen.Overlay is not null && !escaped)
                {
                    // 처음 보는 팝업 문구를 남겨 둔다 (멈춘 사유의 '마지막 팝업'에도 쓰인다)
                    LogPopup(screen.Overlay.Text);
                    log("팝업을 닫을 버튼이 없어 Esc 키를 눌러 봅니다.");
                    await page.Keyboard.PressAsync("Escape");
                    (escaped, lastChange) = (true, DateTime.Now);
                    continue;
                }

                throw await FailAsync(page, action.Label, registerClicks > 0);
            }

            if (Increment(actionCounts, $"{fingerprint}|{action.Kind}|{action.Label}") > MaxSameAction)
            {
                throw await FailAsync(page, $"같은 화면에서 '{action.Label}'을(를) 반복해도 진행되지 않습니다.", registerClicks > 0);
            }

            if (action.Kind == ActionKind.Register)
            {
                if (dryRun)
                {
                    log($"[테스트] '{action.Label}' 버튼 직전에서 멈춥니다. 실제로 등록되지 않았습니다.");
                    return;
                }

                // 팝업 없이 같은 등록 버튼을 또 누르게 되면 이미 등록됐을 수 있다. (확인 팝업만 여는 버튼이고 팝업 등록 전이면 괜찮다)
                // 완료 화면으로 넘어가는 중일 수 있어 잠시 기다려 보고, 그래도 아니면 다시 누르지 않고 멈춘다
                var onPage = screen.Overlay is null;
                var safeRetry = pageRegisterOpensPopup && popupRegisterClicks == 0;
                if (registerClicks >= MaxRegisterClicks || (onPage && pageRegisterLabels.Contains(action.Label) && !safeRetry))
                {
                    if (await WaitForDoneAsync(page, overlayBefore: null, stopOnNewPopup: false))
                    {
                        LogDone();
                        return;
                    }

                    var popup = _lastPopup is null ? "" : $" (마지막 팝업: {_lastPopup})";
                    throw await FailAsync(page, $"등록 버튼('{action.Label}')을 다시 눌러야 하는 상황입니다.{popup}", clickedRegister: true);
                }

                var result = await RegisterAsync(page, action, screen);
                if (result == RegisterResult.Done) return;
                if (result == RegisterResult.Blocked) continue;

                registerClicks++;
                if (!onPage)
                {
                    popupRegisterClicks++;
                    continue;
                }

                pageRegisterLabels.Add(action.Label);
                pageRegisterOpensPopup |= OpensRegisterPopup(await ScanAsync(page));
                continue;
            }

            if (action.Kind == ActionKind.Dismiss && screen.Overlay is { } overlay)
            {
                LogPopup(overlay.Text);
                if (Increment(popupCounts, overlay.Text) > MaxSamePopup)
                {
                    throw await FailAsync(page, $"같은 팝업이 계속 뜹니다: {overlay.Text}", registerClicks > 0);
                }
            }

            if (!await TryClickAsync(page, action)) continue;
            log(Describe(action, screen));
            await WaitForChangeAsync(page, fingerprint);
        }

        throw await FailAsync(page, $"{MaxRunTime.TotalSeconds}초 안에 등록을 마치지 못했습니다.", registerClicks > 0);
    }

    /// <summary>
    /// 팝업이 떠 있으면 닫는다 (등록/진행 버튼은 누르지 않는다). 닫았거나 Esc를 눌렀으면 true.
    /// 매장 페이지의 광고·안내 팝업이 하단 버튼을 가릴 때 쓴다.
    /// </summary>
    public async Task<bool> DismissOverlayAsync(IPage page)
    {
        var screen = await ScanAsync(page);
        if (screen.Overlay is not { } overlay) return false;

        LogPopup(overlay.Text);
        var button = ChooseDismiss(screen, overlay);
        if (button is null)
        {
            await page.Keyboard.PressAsync("Escape");
            log("팝업을 닫을 버튼이 없어 Esc 키를 눌렀습니다.");
            return true;
        }

        var action = new StepAction(ActionKind.Dismiss, button.Id, ButtonLabel(button));
        if (!await TryClickAsync(page, action)) return false;
        log(Describe(action, screen));
        await WaitForChangeAsync(page, Fingerprint(screen));
        return true;
    }

    // ── 판단 ──

    private async Task<StepAction> DecideAsync(ScreenState screen, Func<Task<bool>> prepareInputs)
    {
        var overlay = screen.Overlay;
        // 팝업에 가려진 뒤쪽 인원 칸은 클릭이 막히므로, 팝업이 없거나 팝업 안에 인원 칸이 있을 때만 맞춘다
        if ((overlay is null || overlay.HasPartyInputs) && !await prepareInputs())
        {
            return Wait("인원 입력 칸 클릭이 막혀 있습니다.");
        }

        var consent = ChooseConsent(screen.Checks) ?? ChooseRequiredCheck(screen);
        if (consent is not null) return new StepAction(ActionKind.Check, consent.Id, consent.Text);

        var option = ChooseRadio(screen.Radios);
        if (option is not null) return new StepAction(ActionKind.Select, option.Id, option.Text);

        return overlay is null ? DecideOnPage(screen) : DecideInOverlay(screen, overlay);
    }

    private static StepAction DecideInOverlay(ScreenState screen, OverlayInfo overlay)
    {
        var usable = Usable(screen.Buttons);
        var register = usable.LastOrDefault(b => RegisterRegex.IsMatch(b.Text));
        if (register is not null) return Button(ActionKind.Register, register);

        var next = usable.LastOrDefault(b => NextRegex.IsMatch(b.Text));
        if (next is not null) return Button(ActionKind.Next, next);

        // 등록 확인 질문이나 입력이 있는 팝업의 [확인]은 등록일 수 있어 등록 버튼으로 다룬다 (테스트 모드는 여기서 멈춤)
        var confirm = usable.LastOrDefault(b => ConfirmRegex.IsMatch(b.Text));
        if (confirm is not null && (overlay.HasInputs || RegisterQuestionRegex.IsMatch(overlay.Text)))
        {
            return Button(ActionKind.Register, confirm);
        }

        var dismiss = ChooseDismiss(screen, overlay);
        if (dismiss is not null) return Button(ActionKind.Dismiss, dismiss);

        return Wait(StuckReason(screen, "팝업에서 누를 버튼을 찾지 못했습니다."));
    }

    private static StepAction DecideOnPage(ScreenState screen)
    {
        // 매장 페이지에서는 하단 버튼(웨이팅하기)을 다시 누르지 않는다
        var onShopPage = IsShopMainPage(screen.Url);
        var candidates = Usable(screen.Buttons)
            .Where(b => RegisterRegex.IsMatch(b.Text) || NextRegex.IsMatch(b.Text) || ConfirmRegex.IsMatch(b.Text))
            .Where(b => !(onShopPage && b.InDock))
            .ToList();
        // 본문 버튼을 우선하고, 없으면 하단 고정 버튼을 쓴다. 같은 쪽이면 나중에 그려진(DOM 뒤쪽) 버튼
        var button = candidates.LastOrDefault(b => !b.InDock) ?? candidates.LastOrDefault();
        if (button is null) return Wait(StuckReason(screen, "다음에 누를 버튼을 찾지 못했습니다."));

        // 페이지의 [확인]은 마지막 제출 버튼일 수 있어 등록 버튼으로 다룬다
        return NextRegex.IsMatch(button.Text)
            ? Button(ActionKind.Next, button)
            : Button(ActionKind.Register, button);
    }

    /// <summary>안내 팝업을 닫을 버튼: X(문구 없음) → 닫기류 → [확인](등록 질문이 아닐 때) → [취소]</summary>
    private static ButtonInfo? ChooseDismiss(ScreenState screen, OverlayInfo overlay)
    {
        var usable = Usable(screen.Buttons);
        return usable.LastOrDefault(b => b.Icon && (b.Text.Length == 0 || DismissRegex.IsMatch(b.Text)))
            ?? usable.LastOrDefault(b => DismissRegex.IsMatch(b.Text))
            ?? (RegisterQuestionRegex.IsMatch(overlay.Text) ? null : usable.LastOrDefault(b => ConfirmRegex.IsMatch(b.Text)))
            ?? usable.LastOrDefault(b => CancelRegex.IsMatch(b.Text));
    }

    /// <summary>체크할 동의 항목: 전체 동의를 먼저, 그 다음 필수 동의 (선택 동의는 건너뛴다)</summary>
    private static CheckInfo? ChooseConsent(List<CheckInfo> checks)
    {
        var enabled = checks.Where(c => c.Enabled).ToList();
        return enabled.FirstOrDefault(c => AgreeAllRegex.IsMatch(c.Text))
            ?? enabled.FirstOrDefault(c => ConsentRegex.IsMatch(c.Text) && !OptionalConsentRegex.IsMatch(c.Text));
    }

    /// <summary>
    /// 문구 목록에 없는 체크박스라도, 진행 버튼(등록/다음/확인)이 비활성이고 활성 버튼이 없으면 체크해야 진행되는 항목으로 보고 체크한다.
    /// 선택 동의(마케팅 등)는 체크하지 않는다.
    /// </summary>
    private static CheckInfo? ChooseRequiredCheck(ScreenState screen)
    {
        var progress = screen.Buttons
            .Where(b => !DangerRegex.IsMatch(b.Text))
            .Where(b => RegisterRegex.IsMatch(b.Text) || NextRegex.IsMatch(b.Text) || ConfirmRegex.IsMatch(b.Text))
            .ToList();
        if (progress.Count == 0 || progress.Any(b => b.Enabled)) return null;

        return screen.Checks.FirstOrDefault(c => c.Enabled && !OptionalConsentRegex.IsMatch(c.Text));
    }

    /// <summary>아직 아무것도 고르지 않은 선택지(테이블 종류 등)는 선택 가능한 첫 항목을 고른다. 인원은 설정값으로 따로 고른다.</summary>
    private static RadioOption? ChooseRadio(List<RadioGroupInfo> groups) =>
        groups
            .Where(g => !g.AnyChecked && g.Name != CatchTableSelectors.PartySizeRadioName)
            .Select(g => g.Options.FirstOrDefault(o => o.Enabled))
            .FirstOrDefault(o => o is not null);

    private static List<ButtonInfo> Usable(List<ButtonInfo> buttons) =>
        buttons.Where(b => b.Enabled && !DangerRegex.IsMatch(b.Text)).ToList();

    // 진행이 멈춘 이유를 화면 상태로 설명한다
    private static string StuckReason(ScreenState screen, string fallback)
    {
        if (screen.Required.Count > 0) return $"직접 입력해야 하는 칸이 있습니다: {string.Join(", ", screen.Required)}";

        var disabled = screen.Buttons
            .Where(b => !b.Enabled && (RegisterRegex.IsMatch(b.Text) || NextRegex.IsMatch(b.Text) || ConfirmRegex.IsMatch(b.Text)))
            .Select(b => b.Text)
            .ToList();
        if (disabled.Count > 0) return $"'{string.Join("', '", disabled)}' 버튼이 비활성 상태입니다.";

        var noOption = screen.Radios.FirstOrDefault(g => !g.AnyChecked && g.Options.All(o => !o.Enabled) && g.Name != CatchTableSelectors.PartySizeRadioName);
        if (noOption is not null) return "선택 가능한 항목이 없습니다. (인원수에 맞는 테이블이 없을 수 있습니다)";

        return fallback;
    }

    private static StepAction Button(ActionKind kind, ButtonInfo button) => new(kind, button.Id, ButtonLabel(button));

    private static StepAction Wait(string reason) => new(ActionKind.Wait, null, reason);

    private static string ButtonLabel(ButtonInfo button) => button.Text.Length > 0 ? button.Text : "X";

    // ── 실행 ──

    /// <summary>
    /// 등록 버튼을 누르고 완료 화면을 기다린다. 확인 팝업 등 다음 할 일이 생기면 Clicked.
    /// </summary>
    private async Task<RegisterResult> RegisterAsync(IPage page, StepAction action, ScreenState screen)
    {
        _doneBaseline ??= (PathOf(screen.Url), DoneRegex.Matches(screen.OutsideText).Count);
        if (!await TryClickAsync(page, action)) return RegisterResult.Blocked;

        log($"'{action.Label}' 버튼을 눌렀습니다.");
        if (!await WaitForDoneAsync(page, screen.Overlay?.Text, stopOnNewPopup: true)) return RegisterResult.Clicked;

        LogDone();
        return RegisterResult.Done;
    }

    /// <summary>
    /// 등록 확인 팝업이 떴는지 (페이지 등록 버튼이 확인 팝업만 여는 경우).
    /// 팝업에 등록 버튼이 있거나(동의 체크 전이라 비활성일 수 있다), 등록 확인 질문에 [확인]이 있을 때만 인정한다.
    /// 오류/완료 안내의 [확인]은 해당하지 않는다 (그 뒤에 페이지 등록 버튼을 다시 누르면 중복 등록될 수 있다).
    /// </summary>
    private static bool OpensRegisterPopup(ScreenState screen) =>
        screen.Overlay is { } overlay
        && (screen.Buttons.Any(b => RegisterRegex.IsMatch(b.Text))
            || (RegisterQuestionRegex.IsMatch(overlay.Text) && screen.Buttons.Any(b => ConfirmRegex.IsMatch(b.Text))));

    /// <summary>
    /// 완료 화면을 기다린다. stopOnNewPopup이면 새 팝업(확인 팝업, 오류 안내 등)이 뜰 때 바로 false를 돌려 처리하게 한다.
    /// </summary>
    private async Task<bool> WaitForDoneAsync(IPage page, string? overlayBefore, bool stopOnNewPopup)
    {
        var deadline = DateTime.Now + DoneWaitTime;
        do
        {
            var screen = await ScanAsync(page);
            if (IsDone(screen)) return true;
            if (stopOnNewPopup && screen.Overlay is { } overlay && overlay.Text != overlayBefore) return false;

            await Task.Delay(PollInterval);
        }
        while (DateTime.Now < deadline);

        return false;
    }

    /// <summary>
    /// 등록 버튼을 누른 뒤 다음 중 하나면 완료로 본다.
    /// - 주소가 바뀌었다
    /// - 팝업 밖 화면에 완료 문구가 새로 나타났다 (팝업 문구는 "이미 웨이팅 중인 매장이 있습니다"처럼 오류일 수 있어 빼고 본다)
    /// - 완료 안내 팝업이 떴다 (오류 문구, 등록 확인 질문, 등록 버튼이 없는 팝업만)
    /// </summary>
    private bool IsDone(ScreenState screen) =>
        _doneBaseline is { } baseline
        && (PathOf(screen.Url) != baseline.Path
            || DoneRegex.Matches(screen.OutsideText).Count > baseline.DoneCount
            || IsDonePopup(screen));

    private static bool IsDonePopup(ScreenState screen) =>
        screen.Overlay is { } overlay
        && DoneRegex.IsMatch(overlay.Text)
        && !ErrorPopupRegex.IsMatch(overlay.Text)
        && !RegisterQuestionRegex.IsMatch(overlay.Text)
        && !screen.Buttons.Any(b => RegisterRegex.IsMatch(b.Text));

    private void LogDone() =>
        log("웨이팅 등록이 완료된 것으로 보입니다. 캐치테이블 앱에서 꼭 확인해 주세요.");

    /// <summary>짧은 시간 안에 클릭한다. 팝업에 가려지거나 움직이는 중이라 막히면 false (다음 확인 때 다시 판단).</summary>
    private async Task<bool> TryClickAsync(IPage page, StepAction action)
    {
        try
        {
            await page.Locator($"[data-ctbot='{action.TargetId}']").ClickAsync(new LocatorClickOptions { Timeout = ClickTimeoutMs });
            return true;
        }
        catch (TimeoutException)
        {
            log($"'{action.Label}' 클릭이 잠시 막혀 화면을 다시 확인합니다.");
            return false;
        }
    }

    // 눌러서 화면이 바뀔 때까지 잠깐 기다린다 (체크박스를 두 번 눌러 해제하는 일이 없도록)
    private async Task WaitForChangeAsync(IPage page, string fingerprint)
    {
        var deadline = DateTime.Now + ChangeWaitTime;
        while (DateTime.Now < deadline && Fingerprint(await ScanAsync(page)) == fingerprint)
        {
            await Task.Delay(PollInterval);
        }
    }

    private async Task<Exception> FailAsync(IPage page, string reason, bool clickedRegister)
    {
        await diagnostics.SaveAsync(page, reason);
        return clickedRegister
            ? new RegisterUnconfirmedException(reason)
            : new PlaywrightException($"{reason} 매장 페이지로 돌아가 다시 시도합니다.");
    }

    /// <summary>등록 버튼을 누른 뒤 화면으로 결과를 확인하지 못함 (RunAsync에서 API로 등록 여부를 확인한다)</summary>
    private sealed class RegisterUnconfirmedException(string reason) : Exception(reason)
    {
        public string Reason { get; } = reason;
    }

    private string Describe(StepAction action, ScreenState screen) => action.Kind switch
    {
        ActionKind.Check => $"동의 체크: {action.Label}",
        ActionKind.Select => $"선택: {action.Label}",
        ActionKind.Next => $"'{action.Label}' 버튼을 눌렀습니다. ({screen.Header})",
        ActionKind.Dismiss => $"팝업을 닫았습니다. ('{action.Label}')",
        _ => action.Label,
    };

    private void LogPopup(string text)
    {
        _lastPopup = text;
        var kind = ErrorPopupRegex.IsMatch(text) ? "팝업(오류 안내일 수 있음)" : "안내 팝업";
        if (_loggedMessages.Add(text)) log($"{kind}: {text}");
    }

    private static int Increment(Dictionary<string, int> counts, string key) =>
        counts[key] = counts.GetValueOrDefault(key) + 1;

    // ── 화면 읽기 ──

    private static async Task<ScreenState> ScanAsync(IPage page)
    {
        var json = await page.EvaluateAsync<string>(ScanScript, new object[]
        {
            ProgressPattern, CatchTableSelectors.ModalElement, CatchTableSelectors.Dock,
            CatchTableSelectors.AnyCounter, CatchTableSelectors.PageHeader, CatchTableSelectors.PartySizeRadioName,
        });
        return JsonSerializer.Deserialize<ScreenState>(json, JsonOptions)
            ?? throw new PlaywrightException("화면 정보를 읽지 못했습니다.");
    }

    // 화면이 바뀌었는지 비교하는 값
    private static string Fingerprint(ScreenState s) => string.Join("|",
        s.Url, s.Header, s.Overlay?.Text ?? "",
        string.Join(",", s.Buttons.Select(b => $"{b.Text}:{b.Enabled}")),
        string.Join(",", s.Checks.Select(c => c.Text)),
        string.Join(",", s.Radios.Select(g => g.AnyChecked)));

    private static string PathOf(string url) => new Uri(url).AbsolutePath;

    // /ct/shop/{별칭} 그 자체 (하위 경로인 /waiting 등은 아님)
    private static bool IsShopMainPage(string url)
    {
        var segments = PathOf(url).Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length == 3 && segments[0] == "ct" && segments[1] == "shop";
    }

    /// <summary>
    /// 화면에서 팝업, 버튼, 체크박스, 선택지를 읽는다. 누를 요소에는 data-ctbot 번호를 붙여 C#에서 찾게 한다.
    /// 팝업: role=dialog 등 명시적인 팝업이 없으면, 진행 버튼을 실제로 덮고 있는 요소(elementFromPoint)가 속한 층을 팝업으로 본다.
    /// </summary>
    private const string ScanScript = """
        ([progressSource, modalSel, dockSel, counterSel, headerSel, partyName]) => {
          const progress = new RegExp(progressSource, 'i');
          const buttonSel = 'button, [role=button], input[type=button], input[type=submit]';
          for (const el of document.querySelectorAll('[data-ctbot]')) el.removeAttribute('data-ctbot');
          let seq = 0;
          const tag = el => { el.setAttribute('data-ctbot', String(++seq)); return String(seq); };
          const norm = s => (s ?? '').replace(/\s+/g, ' ').trim();
          const shown = el => {
            if (!el?.isConnected) return false;
            const r = el.getBoundingClientRect();
            return r.width >= 1 && r.height >= 1 && el.checkVisibility({ checkOpacity: true, checkVisibilityCSS: true });
          };
          const enabled = el => !el.disabled && el.getAttribute('aria-disabled') !== 'true' && !el.closest('fieldset:disabled');
          const textOf = el => norm(el.innerText || el.value || el.getAttribute('aria-label') || el.title);
          const labelOf = el => el.closest('label') ?? (el.id ? document.querySelector(`label[for="${CSS.escape(el.id)}"]`) : null);
          const coverOf = el => {
            const r = el.getBoundingClientRect();
            if (r.bottom <= 0 || r.top >= innerHeight) return null;
            const x = Math.min(Math.max(r.left + r.width / 2, 1), innerWidth - 1);
            const y = Math.min(Math.max(r.top + r.height / 2, 1), innerHeight - 1);
            const top = document.elementFromPoint(x, y);
            return !top || el.contains(top) || top.contains(el) ? null : top;
          };

          const modals = [...document.querySelectorAll(modalSel)].filter(shown);
          let overlay = modals.at(-1) ?? null;
          if (!overlay) {
            for (const b of document.querySelectorAll(buttonSel)) {
              if (!shown(b) || !progress.test(textOf(b))) continue;
              const cover = coverOf(b);
              // 하단 고정 바·상단 제목에 잠깐 가려진 것은 팝업이 아니다
              if (!cover || cover.closest(dockSel) || cover.closest(headerSel)) continue;
              // 반투명 배경과 시트가 형제로 붙어 있는 경우가 많아, 버튼이 있는 층까지 위로 올라간다
              let layer = cover;
              while (layer.parentElement && layer.parentElement !== document.body
                     && !layer.parentElement.contains(b) && !layer.querySelector(buttonSel)) {
                layer = layer.parentElement;
              }
              // 화면을 크게 덮는 층만 팝업으로 본다 (작은 고정 바 제외). 감싸는 요소는 크기가 0일 수 있어 덮은 요소 크기도 본다
              const area = el => { const r = el.getBoundingClientRect(); return r.width * r.height; };
              if (Math.max(area(layer), area(cover)) < innerWidth * innerHeight * 0.25) continue;
              overlay = layer;
              break;
            }
          }

          const scope = overlay ?? document.body;
          const buttons = [...scope.querySelectorAll(buttonSel)]
            .filter(b => shown(b) && !b.closest(counterSel))
            .map(b => ({ id: tag(b), text: textOf(b), icon: !norm(b.innerText || b.value), enabled: enabled(b), inDock: !!b.closest(dockSel) }));

          const checks = [];
          for (const c of scope.querySelectorAll('input[type=checkbox], [role=checkbox]')) {
            const checked = c.matches('input') ? c.checked : c.getAttribute('aria-checked') === 'true';
            if (checked) continue;
            const label = labelOf(c);
            const target = shown(c) ? c : label && shown(label) ? label : c.parentElement && shown(c.parentElement) ? c.parentElement : null;
            if (!target) continue;
            checks.push({ id: tag(target), text: norm((label ?? c.closest('li') ?? c.parentElement)?.innerText), enabled: enabled(c) });
          }

          const groups = new Map();
          for (const r of scope.querySelectorAll('input[type=radio], [role=radio]')) {
            const isInput = r.matches('input');
            const key = isInput && r.name ? 'name:' + r.name : (r.closest('[role=radiogroup]') ?? r.parentElement);
            let group = groups.get(key);
            if (!group) groups.set(key, group = { name: isInput ? r.name : '', anyChecked: false, options: [] });
            if (isInput ? r.checked : r.getAttribute('aria-checked') === 'true') group.anyChecked = true;
            const label = isInput ? labelOf(r) : null;
            const target = shown(r) ? r : label && shown(label) ? label : null;
            if (target) group.options.push({ id: tag(target), text: norm((label ?? r).innerText || r.getAttribute('aria-label') || r.value), enabled: enabled(r) });
          }

          const required = [...scope.querySelectorAll('input:not([type=hidden]):not([type=checkbox]):not([type=radio]), textarea, select')]
            .filter(e => shown(e) && (e.required || e.getAttribute('aria-required') === 'true') && !e.value)
            .map(e => norm(e.getAttribute('placeholder') || labelOf(e)?.innerText || e.name));

          const hasInputs = !!overlay?.querySelector(`input:not([type=hidden]), select, textarea, [role=checkbox], [role=radio], ${counterSel}`);
          const hasPartyInputs = !!overlay?.querySelector(`${counterSel}, input[name="${partyName}"]`);
          return JSON.stringify({
            url: location.href,
            header: norm(document.querySelector(headerSel)?.innerText),
            overlay: overlay ? { text: norm(overlay.innerText).slice(0, 300), hasInputs, hasPartyInputs } : null,
            buttons, checks, radios: [...groups.values()], required,
            // 떠 있는 팝업 문구를 모두 뺀 화면 문구
            outsideText: [...modals, overlay].filter(Boolean)
              .reduce((text, el) => text.replace(norm(el.innerText), ''), norm(document.body.innerText)),
          });
        }
        """;
}

/// <summary>화면 스캔 결과. OutsideText: 팝업을 뺀 화면 문구 (완료 판단용)</summary>
internal sealed record ScreenState(
    string Url, string Header, OverlayInfo? Overlay,
    List<ButtonInfo> Buttons, List<CheckInfo> Checks, List<RadioGroupInfo> Radios, List<string> Required,
    string OutsideText);

/// <summary>떠 있는 팝업. HasInputs: 입력 칸(체크박스, 선택지, 인원 등)이 있는 팝업, HasPartyInputs: 인원 입력 칸이 있는 팝업</summary>
internal sealed record OverlayInfo(string Text, bool HasInputs, bool HasPartyInputs);

/// <summary>버튼. Icon: 문구 없이 아이콘만 있는 버튼(X 등), Text에는 aria-label이 들어갈 수 있다</summary>
internal sealed record ButtonInfo(string Id, string Text, bool Icon, bool Enabled, bool InDock);

/// <summary>체크하지 않은 체크박스</summary>
internal sealed record CheckInfo(string Id, string Text, bool Enabled);

/// <summary>라디오 선택지 묶음</summary>
internal sealed record RadioGroupInfo(string Name, bool AnyChecked, List<RadioOption> Options);

internal sealed record RadioOption(string Id, string Text, bool Enabled);
