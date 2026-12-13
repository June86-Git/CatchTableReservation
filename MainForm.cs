using System.Globalization;
using System.Media;

namespace CatchTableReservation;

/// <summary>
/// 예약 조건 입력, 서버 시각/카운트다운 표시, 실행 로그를 보여주는 메인 화면
/// </summary>
public sealed class MainForm : Form
{
    private readonly TextBox _shopNameBox = new() { Dock = DockStyle.Fill };
    private readonly TextBox _shopUrlBox = new() { Dock = DockStyle.Fill, PlaceholderText = "(선택) https://app.catchtable.co.kr/ct/shop/..." };
    // 인원: 성인 / 유아 / 유아용 의자 (매장 화면에 맞춰 입력, 총 인원만 받는 매장은 성인+유아)
    private readonly NumericUpDown _adultsBox = new() { Minimum = 1, Maximum = 20, Value = 2, Width = 60 };
    private readonly NumericUpDown _infantsBox = new() { Minimum = 0, Maximum = 10, Value = 1, Width = 60 };
    private readonly NumericUpDown _highChairsBox = new() { Minimum = 0, Maximum = 10, Value = 1, Width = 60 };
    private readonly DateTimePicker _reservationDatePicker = new() { Format = DateTimePickerFormat.Long, Width = 200 };
    private readonly TextBox _timesBox = new() { Dock = DockStyle.Fill, PlaceholderText = "우선순위 순서로 입력 (예: 18:00, 19:30)" };
    // 오픈 일시는 날짜(달력)와 시간(시:분:초)을 나눠 입력받는다
    private readonly DateTimePicker _openDatePicker = new() { Format = DateTimePickerFormat.Long, Width = 200 };
    private readonly DateTimePicker _openClockPicker = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm:ss", ShowUpDown = true, Width = 100 };
    // 감시 방식과 방식별 설정 (고른 방식의 설정만 보인다)
    private readonly ComboBox _watchModeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly NumericUpDown _retrySecondsBox = new() { Minimum = 5, Maximum = 600, Value = 30, Width = 70 };
    private readonly NumericUpDown _rangeMinutesBox = new() { Minimum = 1, Maximum = 180, Value = 30, Width = 70 };
    private readonly DateTimePicker _endDatePicker = new() { Format = DateTimePickerFormat.Long, Width = 200 };
    private readonly DateTimePicker _endClockPicker = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm:ss", ShowUpDown = true, Width = 100 };
    private readonly NumericUpDown _pollSecondsBox = new() { Minimum = 1, Maximum = 300, Value = 5, Width = 70 };
    private readonly Label _openTimeLabel = new() { Text = "오픈 일시", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 10, 3) };
    private FlowLayoutPanel _fixedSettings = null!;
    private FlowLayoutPanel _rangeSettings = null!;
    private FlowLayoutPanel _continuousSettings = null!;
    private FlowLayoutPanel _pollSettings = null!;
    private readonly Label _pollLabel = InlineLabel("확인 간격");
    private readonly CheckBox _dryRunCheck = new() { Text = "웨이팅 테스트 (마지막 등록 버튼 직전에서 멈춤)", AutoSize = true };

    private readonly Button _lookupButton = new() { Text = "매장 조회", AutoSize = true };
    private readonly Label _shopInfoLabel = new() { AutoSize = true, Text = "업체명 입력 후 [매장 조회]를 누르면 오픈 일정과 시간을 추천합니다.", ForeColor = SystemColors.GrayText };
    private readonly CheckedListBox _slotList = new() { CheckOnClick = true, MultiColumn = true, ColumnWidth = 95, Height = 48, Dock = DockStyle.Fill };
    private readonly List<TimeOnly> _checkedTimes = [];
    private string? _autoFilledUrl;

    // 업체명 자동완성: 입력이 잠시 멈추면 추천 매장을 찾아 아래 목록에 보여준다
    private readonly ListBox _suggestList = new() { Dock = DockStyle.Fill, Height = 110, Visible = false, IntegralHeight = false };
    private readonly System.Windows.Forms.Timer _suggestTimer = new() { Interval = 300 };
    private bool _suppressSuggest;
    private bool _suggestBusy;
    private bool _busy;

    private readonly Button _openBrowserButton = new() { Text = "브라우저 열기 (로그인)", AutoSize = true };
    private readonly Button _startButton = new() { Text = "예약 대기 시작", AutoSize = true };
    private readonly Button _stopButton = new() { Text = "중지", AutoSize = true, Enabled = false };
    private readonly Label _clockLabel = new() { AutoSize = true, Font = new Font("Consolas", 11F) };
    private readonly TextBox _logBox = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly System.Windows.Forms.Timer _clockTimer = new() { Interval = 100 };

    private readonly ServerTimeSync _timeSync = new();
    private readonly CatchTableBot _bot;
    private readonly ReservationRunner _runner;
    private CancellationTokenSource? _cts;

    // 로그 파일 저장에 실패하면 이후로는 화면에만 남긴다
    private bool _logFileEnabled = true;

    public MainForm()
    {
        _bot = new CatchTableBot(Log);
        _runner = new ReservationRunner(_bot, _timeSync, Log);

        Text = "캐치테이블 자동 예약";
        Size = new Size(680, 780);
        MinimumSize = new Size(600, 640);
        StartPosition = FormStartPosition.CenterScreen;

        OpenTime = NextHour(DateTime.Now);
        EndTime = NextHour(DateTime.Now).AddHours(3);
        _watchModeBox.Items.AddRange(["정해진 시각 (오픈 시각을 확실히 알 때)", "예상 시각 ± 범위 (대략 알 때)", "상시 감시 (시각이 일정하지 않을 때)"]);
        _watchModeBox.SelectedIndex = 0;
        Controls.Add(BuildLayout());
        ShowWatchSettings();

        _watchModeBox.SelectedIndexChanged += (_, _) => ShowWatchSettings();
        _infantsBox.ValueChanged += OnInfantsChanged;
        _lookupButton.Click += OnLookupClick;
        _shopNameBox.TextChanged += OnShopNameChanged;
        _shopNameBox.KeyDown += OnShopNameKeyDown;
        _suggestTimer.Tick += OnSuggestTimerTick;
        _suggestList.Click += (_, _) => SelectSuggestion();
        _suggestList.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) SelectSuggestion(); };
        _slotList.ItemCheck += OnSlotItemCheck;
        _openBrowserButton.Click += OnOpenBrowserClick;
        _startButton.Click += OnStartClick;
        _stopButton.Click += (_, _) => _cts?.Cancel();
        _clockTimer.Tick += (_, _) => UpdateClock();
        Shown += OnShown;
        FormClosing += OnFormClosing;
    }

    private TableLayoutPanel BuildLayout()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddRow(layout, "업체명", BuildShopNameRow());
        AddRow(layout, "조회 결과", _shopInfoLabel);
        AddRow(layout, "매장 URL", _shopUrlBox);
        AddRow(layout, "인원", BuildPartyRow());
        AddRow(layout, "예약 날짜", _reservationDatePicker);
        AddRow(layout, "추천 시간", _slotList);
        AddRow(layout, "희망 시간", _timesBox);
        AddRow(layout, "감시 방식", _watchModeBox);
        layout.Controls.Add(_openTimeLabel);
        layout.Controls.Add(BuildOpenTimeRow());
        AddRow(layout, "감시 설정", BuildWatchSettingsRow());
        AddRow(layout, "", _dryRunCheck);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([_openBrowserButton, _startButton, _stopButton]);
        layout.Controls.Add(buttons);
        layout.SetColumnSpan(buttons, 2);

        layout.Controls.Add(_clockLabel);
        layout.SetColumnSpan(_clockLabel, 2);

        layout.Controls.Add(_logBox);
        layout.SetColumnSpan(_logBox, 2);

        // RowStyles는 줄 번호 순서로 적용되므로, 모든 줄은 내용 크기로 두고 로그 줄만 남은 공간을 쓴다
        var logRow = layout.GetPositionFromControl(_logBox).Row;
        for (var row = 0; row <= logRow; row++)
        {
            layout.RowStyles.Add(row == logRow ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        }

        return layout;
    }

    private TableLayoutPanel BuildShopNameRow()
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(_shopNameBox);
        row.Controls.Add(_lookupButton);
        row.Controls.Add(_suggestList);
        row.SetColumnSpan(_suggestList, 2);
        return row;
    }

    private FlowLayoutPanel BuildPartyRow()
    {
        var row = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        row.Controls.AddRange([
            InlineLabel("성인"), _adultsBox,
            InlineLabel("유아"), _infantsBox,
            InlineLabel("유아용 의자"), _highChairsBox,
        ]);
        return row;
    }

    // 유아용 의자는 유아 수보다 많을 수 없다
    private void OnInfantsChanged(object? sender, EventArgs e)
    {
        _highChairsBox.Maximum = _infantsBox.Value;
    }

    private FlowLayoutPanel BuildOpenTimeRow()
    {
        var row = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        row.Controls.AddRange([_openDatePicker, _openClockPicker]);
        return row;
    }

    /// <summary>오픈 일시 (날짜 칸 + 시간 칸)</summary>
    private DateTime OpenTime
    {
        get => CombineDateTime(_openDatePicker, _openClockPicker);
        set => SplitDateTime(value, _openDatePicker, _openClockPicker);
    }

    /// <summary>상시 감시 종료 일시 (날짜 칸 + 시간 칸)</summary>
    private DateTime EndTime
    {
        get => CombineDateTime(_endDatePicker, _endClockPicker);
        set => SplitDateTime(value, _endDatePicker, _endClockPicker);
    }

    private static DateTime CombineDateTime(DateTimePicker date, DateTimePicker clock) =>
        date.Value.Date + clock.Value.TimeOfDay;

    private static void SplitDateTime(DateTime value, DateTimePicker date, DateTimePicker clock)
    {
        date.Value = value.Date;
        clock.Value = DateTime.Today + value.TimeOfDay;
    }

    private WatchMode SelectedWatchMode => (WatchMode)_watchModeBox.SelectedIndex;

    /// <summary>
    /// 방식별 설정 줄을 만든다. 세 묶음을 한 줄에 넣고 고른 방식의 묶음만 보이게 한다.
    /// </summary>
    private FlowLayoutPanel BuildWatchSettingsRow()
    {
        _fixedSettings = SettingsGroup(_retrySecondsBox, InlineLabel("초 동안 0.5초 간격으로 재시도"));
        _rangeSettings = SettingsGroup(InlineLabel("±"), _rangeMinutesBox, InlineLabel("분 (예상 시각 ±1분은 0.5초 간격)"));
        _continuousSettings = SettingsGroup(InlineLabel("종료"), _endDatePicker, _endClockPicker);
        _pollSettings = SettingsGroup(_pollLabel, _pollSecondsBox, InlineLabel("초"));

        var row = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = true, Dock = DockStyle.Fill };
        row.Controls.AddRange([_fixedSettings, _rangeSettings, _continuousSettings, _pollSettings]);
        return row;
    }

    private static FlowLayoutPanel SettingsGroup(params Control[] controls)
    {
        var group = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        group.Controls.AddRange(controls);
        return group;
    }

    private static Label InlineLabel(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };

    /// <summary>
    /// 고른 감시 방식에 맞는 설정만 보이게 한다. 상시 감시는 오픈 일시를 쓰지 않는다.
    /// </summary>
    private void ShowWatchSettings()
    {
        var mode = SelectedWatchMode;
        _fixedSettings.Visible = mode == WatchMode.FixedTime;
        _rangeSettings.Visible = mode == WatchMode.Range;
        _continuousSettings.Visible = mode == WatchMode.Continuous;
        _pollSettings.Visible = mode != WatchMode.FixedTime;
        _pollLabel.Text = mode == WatchMode.Range ? "그 외 확인 간격" : "확인 간격";

        _openTimeLabel.Text = mode == WatchMode.Range ? "예상 일시" : "오픈 일시";
        _openDatePicker.Enabled = _openClockPicker.Enabled = mode != WatchMode.Continuous;
    }

    private static void AddRow(TableLayoutPanel layout, string label, Control input)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 10, 3) });
        layout.Controls.Add(input);
    }

    private async void OnShown(object? sender, EventArgs e)
    {
        _clockTimer.Start();
        await _runner.SyncTimeAsync(CancellationToken.None);
    }

    private async void OnOpenBrowserClick(object? sender, EventArgs e)
    {
        _openBrowserButton.Enabled = false;
        try
        {
            await _bot.OpenBrowserAsync();
        }
        catch (Exception ex)
        {
            ShowError("브라우저를 열지 못했습니다.", ex);
        }
        finally
        {
            _openBrowserButton.Enabled = true;
        }
    }

    private async void OnLookupClick(object? sender, EventArgs e)
    {
        var shopName = _shopNameBox.Text.Trim();
        var shopUrl = _shopUrlBox.Text.Trim();
        if (shopName.Length == 0 && shopUrl.Length == 0)
        {
            ShowWarning("업체명 또는 매장 URL을 입력해 주세요.");
            return;
        }

        SetRunning(true, stoppable: false);
        try
        {
            Log("매장을 조회합니다...");
            await _bot.OpenBrowserAsync();
            var info = await _bot.InspectShopAsync(shopName, shopUrl.Length == 0 ? null : shopUrl);
            ShowShopInfo(info);
        }
        catch (Exception ex)
        {
            ShowError("매장 조회에 실패했습니다.", ex);
        }
        finally
        {
            SetRunning(false);
        }
    }

    /// <summary>
    /// 조회 결과를 보여주고 매장 URL, 오픈 일시, 추천 시간 목록을 채운다.
    /// </summary>
    private void ShowShopInfo(ShopInfo info)
    {
        _shopUrlBox.Text = info.Url;
        _autoFilledUrl = info.Url;
        if ((info.OpenTime ?? info.RecommendedWaitingOpen) is { } openTime)
        {
            OpenTime = openTime;
        }

        _shopInfoLabel.ForeColor = SystemColors.ControlText;
        _shopInfoLabel.Text = DescribeShop(info);
        FillSlotList(info.SlotTimes);
        Log($"매장 조회 완료: {info.Name}");
    }

    /// <summary>
    /// 업체명을 바꾸면 이전 조회로 채워진 URL과 결과를 지운다. (URL이 업체명보다 우선이라 남아 있으면 이전 매장으로 간다)
    /// 사용자가 직접 입력한 URL은 그대로 둔다.
    /// </summary>
    private void OnShopNameChanged(object? sender, EventArgs e)
    {
        if (_suppressSuggest) return;

        _suggestTimer.Stop();
        _suggestTimer.Start();
        ClearAutoFilledShop();
    }

    private void ClearAutoFilledShop()
    {
        if (_autoFilledUrl is null) return;

        if (_shopUrlBox.Text == _autoFilledUrl)
        {
            _shopUrlBox.Clear();
        }

        _autoFilledUrl = null;
        _shopInfoLabel.ForeColor = SystemColors.GrayText;
        _shopInfoLabel.Text = "업체명이 바뀌었습니다. [매장 조회]를 다시 눌러 주세요.";
        FillSlotList([]);
    }

    /// <summary>
    /// 입력이 멈추면 추천 매장을 조회한다. 브라우저가 필요해서 처음에는 브라우저를 연다.
    /// </summary>
    private async void OnSuggestTimerTick(object? sender, EventArgs e)
    {
        _suggestTimer.Stop();
        var query = _shopNameBox.Text.Trim();
        if (query.Length == 0)
        {
            ShowSuggestions([]);
            return;
        }

        // 실행 중이거나 이전 조회가 끝나지 않았으면 건너뛴다 (조회가 끝나면 입력이 바뀌었는지 다시 확인한다)
        if (_busy || _suggestBusy) return;

        _suggestBusy = true;
        try
        {
            await _bot.OpenBrowserAsync();
            var suggestions = await _bot.AutocompleteAsync(query);
            if (_shopNameBox.Text.Trim() == query)
            {
                ShowSuggestions(suggestions);
            }
            else
            {
                _suggestTimer.Start();
            }
        }
        catch (Exception ex) when (ex is CatchTableApiException or Microsoft.Playwright.PlaywrightException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Log($"업체명 자동완성 실패: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _suggestBusy = false;
        }
    }

    private void ShowSuggestions(IReadOnlyList<ShopSuggestion> suggestions)
    {
        _suggestList.Items.Clear();
        foreach (var suggestion in suggestions)
        {
            _suggestList.Items.Add(suggestion);
        }

        _suggestList.Visible = suggestions.Count > 0;
    }

    // 업체명 칸에서 ↓를 누르면 추천 목록으로 이동한다
    private void OnShopNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Down || !_suggestList.Visible) return;

        _suggestList.Focus();
        _suggestList.SelectedIndex = 0;
        e.Handled = true;
    }

    /// <summary>
    /// 추천 매장을 고르면 업체명과 매장 URL을 채우고 바로 매장 조회를 실행한다.
    /// </summary>
    private void SelectSuggestion()
    {
        if (_suggestList.SelectedItem is not ShopSuggestion suggestion) return;

        _suppressSuggest = true;
        _shopNameBox.Text = suggestion.Name;
        _suppressSuggest = false;

        _shopUrlBox.Text = suggestion.Url;
        _autoFilledUrl = suggestion.Url;
        ShowSuggestions([]);
        OnLookupClick(this, EventArgs.Empty);
    }

    private static string DescribeShop(ShopInfo info)
    {
        var type = (info.HasReservation, info.HasWaiting) switch
        {
            (true, true) => "예약 + 웨이팅 (희망 시간을 넣으면 예약, 비우면 웨이팅)",
            (true, false) => "예약",
            (false, true) => "웨이팅 (날짜·희망 시간 입력 불필요)",
            _ => "예약/웨이팅 없음",
        };

        var lines = new List<string> { $"{info.Name} · {type}" };
        if (info.HasReservation)
        {
            lines.Add(info.OpenTime is { } openTime
                ? $"예약 오픈: {openTime:yyyy-MM-dd HH:mm} → 오픈 일시에 자동 입력"
                : "예약 오픈 일정 정보 없음 (오픈 일시를 직접 입력해 주세요)");
            if (info.ReservablePeriod is not null) lines.Add(info.ReservablePeriod);
        }

        if (info.HasWaiting)
        {
            lines.Add($"웨이팅 상태: {info.WaitingStatus}");
            lines.Add(info.HasRemoteWaiting
                ? "원격 줄서기 가능 (매장에 가지 않고 등록)"
                : "⚠ 원격 줄서기 불가 (매장 현장에서만 등록 가능할 수 있습니다)");
            lines.AddRange(DescribeWaitingSchedule(info));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static IEnumerable<string> DescribeWaitingSchedule(ShopInfo info)
    {
        if (info.WaitingToday is not { } today)
        {
            yield return "웨이팅 운영 시간을 읽지 못했습니다. 오픈 일시를 직접 입력해 주세요.";
            yield break;
        }

        var reason = today.IsAvailable ? "지금 웨이팅 받는 중" : $"지금 웨이팅 안 받음 ({DescribeDisabledReason(today.DisabledReason)})";
        yield return $"오늘 운영: {today.OperationStart:HH:mm} ~ {today.OperationEnd:HH:mm} · {reason}";

        if (info.RecommendedWaitingOpen is not { } recommended) yield break;
        yield return $"추천 오픈: {recommended:MM-dd HH:mm} (오늘 운영 시작 기준) → 오픈 일시에 자동 입력";

        // 요일별 기본 시각이 오늘 실제 시각과 다르면 오픈 시각이 일정하지 않은 매장일 수 있다
        if (info.WeeklyStartTime is { } weekly && weekly != TimeOnly.FromDateTime(recommended))
        {
            yield return $"※ 요일별 기본 시작은 {weekly:HH:mm}이라 다를 수 있습니다. '예상 시각 ± 범위' 감시를 추천합니다.";
        }
    }

    private static string DescribeDisabledReason(string? reason) => reason switch
    {
        "CLOSED_MANUALLY" => "매장에서 직접 마감",
        null or "" => "사유 없음",
        _ => reason,
    };

    private void FillSlotList(IReadOnlyList<TimeOnly> times)
    {
        _checkedTimes.Clear();
        _slotList.Items.Clear();
        foreach (var time in times)
        {
            _slotList.Items.Add(new SlotItem(time));
        }
    }

    /// <summary>
    /// 추천 시간을 체크한 순서대로 희망 시간 칸에 넣는다.
    /// </summary>
    private void OnSlotItemCheck(object? sender, ItemCheckEventArgs e)
    {
        var time = ((SlotItem)_slotList.Items[e.Index]).Time;
        _checkedTimes.Remove(time);
        if (e.NewValue == CheckState.Checked)
        {
            _checkedTimes.Add(time);
        }

        _timesBox.Text = string.Join(", ", _checkedTimes.Select(t => t.ToString("HH:mm", CultureInfo.InvariantCulture)));
    }

    // 목록에는 "오후 6:00"으로 보이고, 값은 시각으로 들고 있는다
    private sealed record SlotItem(TimeOnly Time)
    {
        public override string ToString() => PageHelpers.FormatSlotLabel(Time);
    }

    private async void OnStartClick(object? sender, EventArgs e)
    {
        var config = ReadConfig();
        if (config is null) return;

        _cts = new CancellationTokenSource();
        SetRunning(true);
        // 자리를 비운 동안 화면이 꺼져 대기 모드로 들어가면 감시가 멈추므로 막는다 (UI 스레드에서 시작/해제)
        using var keepAwake = KeepAwake.Start(Log);
        try
        {
            if (await _runner.RunAsync(config, _cts.Token))
            {
                NotifySuccess();
            }
            else
            {
                Log("재시도 시간 안에 예약/웨이팅에 성공하지 못했습니다.");
            }
        }
        catch (OperationCanceledException)
        {
            Log("사용자가 중지했습니다.");
        }
        catch (Exception ex)
        {
            ShowError("예약 진행 중 오류가 발생했습니다.", ex);
        }
        finally
        {
            SetRunning(false);
            _cts.Dispose();
            _cts = null;
        }
    }

    /// <summary>
    /// 입력값을 검증해 예약 조건으로 만든다. 잘못된 값이 있으면 안내 후 null을 반환한다.
    /// </summary>
    private ReservationConfig? ReadConfig()
    {
        var shopName = _shopNameBox.Text.Trim();
        var shopUrl = _shopUrlBox.Text.Trim();
        if (shopName.Length == 0 && shopUrl.Length == 0)
        {
            ShowWarning("업체명 또는 매장 URL을 입력해 주세요.");
            return null;
        }

        // 웨이팅 매장은 희망 시간을 비워 둔다
        var times = ParseTimes(_timesBox.Text);
        if (times is null)
        {
            ShowWarning("희망 시간을 HH:mm 형식으로, 쉼표로 구분해 입력해 주세요. (예: 18:00, 19:30)");
            return null;
        }

        return new ReservationConfig
        {
            ShopName = shopName,
            ShopUrl = shopUrl.Length == 0 ? null : shopUrl,
            Adults = (int)_adultsBox.Value,
            Infants = (int)_infantsBox.Value,
            HighChairs = (int)_highChairsBox.Value,
            ReservationDate = DateOnly.FromDateTime(_reservationDatePicker.Value),
            PreferredTimes = times,
            WatchMode = SelectedWatchMode,
            OpenTime = OpenTime,
            RetrySeconds = (int)_retrySecondsBox.Value,
            RangeMinutes = (int)_rangeMinutesBox.Value,
            EndTime = EndTime,
            PollSeconds = (int)_pollSecondsBox.Value,
            WaitingDryRun = _dryRunCheck.Checked,
        };
    }

    private static List<TimeOnly>? ParseTimes(string text)
    {
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var times = new List<TimeOnly>();
        foreach (var part in parts)
        {
            if (!TimeOnly.TryParseExact(part, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                return null;
            }

            times.Add(time);
        }

        return times;
    }

    private void UpdateClock()
    {
        var now = _timeSync.Now;
        // 상시 감시는 오픈 시각이 없으므로 종료까지 남은 시간을 보여준다
        var (label, target) = SelectedWatchMode == WatchMode.Continuous ? ("감시 종료까지", EndTime) : ("오픈까지", OpenTime);
        var remaining = target - now;
        var countdown = remaining > TimeSpan.Zero ? remaining.ToString(@"d\.hh\:mm\:ss") : "지남";
        _clockLabel.Text = $"서버 시각 {now:HH:mm:ss.f}  |  오차 {_timeSync.Offset.TotalMilliseconds:+0;-0;0}ms  |  {label} {countdown}";
    }

    private void SetRunning(bool running, bool stoppable = true)
    {
        // 실행/조회 중에는 브라우저 페이지가 이동하므로 자동완성을 멈춘다
        _busy = running;
        _startButton.Enabled = !running;
        _openBrowserButton.Enabled = !running;
        _lookupButton.Enabled = !running;
        _stopButton.Enabled = running && stoppable;
    }

    private void NotifySuccess()
    {
        Log("자동 진행을 마쳤습니다! 브라우저에서 결과를 확인해 주세요.");
        SystemSounds.Exclamation.Play();
        MessageBox.Show(this, "자동 진행을 마쳤습니다.\n브라우저에서 결과를 확인해 주세요.\n(예약 매장은 결제를 직접 진행해 주세요)", "완료",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void Log(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => Log(message));
            return;
        }

        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}";
        _logBox.AppendText(line);
        AppendLogFile(line);
    }

    /// <summary>
    /// 앱을 닫은 뒤에도 원인을 확인할 수 있도록 로그를 날짜별 파일에도 남긴다.
    /// 저장에 실패하면 화면에 한 번 알리고 이후로는 파일 저장을 멈춘다.
    /// </summary>
    private void AppendLogFile(string line)
    {
        if (!_logFileEnabled) return;

        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            File.AppendAllText(Path.Combine(AppPaths.LogDir, $"{DateTime.Now:yyyy-MM-dd}.log"), line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logFileEnabled = false;
            _logBox.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] 로그 파일 저장에 실패해 이후로는 화면에만 남깁니다: {ex.Message}{Environment.NewLine}");
        }
    }

    private void ShowWarning(string message) =>
        MessageBox.Show(this, message, "입력 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private void ShowError(string message, Exception ex)
    {
        Log($"{message} {ex.Message}");
        MessageBox.Show(this, $"{message}\n\n{ex.Message}", "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        _cts?.Cancel();
        _clockTimer.Stop();
        _timeSync.Dispose();
        try
        {
            await _bot.DisposeAsync();
        }
        catch (Exception ex)
        {
            // 창이 닫히는 중이라 화면 대신 디버그 출력으로 남긴다
            System.Diagnostics.Debug.WriteLine($"브라우저 종료 실패: {ex}");
        }
    }

    private static DateTime NextHour(DateTime time) =>
        new DateTime(time.Year, time.Month, time.Day, time.Hour, 0, 0).AddHours(1);
}
