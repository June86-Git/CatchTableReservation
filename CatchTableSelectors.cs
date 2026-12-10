namespace CatchTableReservation;

/// <summary>
/// 캐치테이블 화면 요소를 찾는 selector 모음.
/// 사이트 화면이 바뀌면 이 파일만 고치면 된다.
/// </summary>
internal static class CatchTableSelectors
{
    /// <summary>통합 검색 페이지 (메인 화면은 자동화 브라우저에서 오류 팝업이 떠서 직접 이동한다)</summary>
    public const string SearchPageUrl = "https://app.catchtable.co.kr/ct/search/total";

    /// <summary>매장 상세 페이지 주소 형식 ({0} = 매장 ID)</summary>
    public const string ShopPageUrlFormat = "https://app.catchtable.co.kr/ct/shop/{0}";

    /// <summary>검색어 입력창 (placeholder 문구가 매번 바뀌어 화면에 보이는 input으로 찾는다)</summary>
    public const string SearchInput = "input:visible";

    /// <summary>지도 검색 결과 화면 주소 패턴</summary>
    public const string SearchMapPattern = "/search-map";

    /// <summary>매장 상세 페이지 주소 패턴</summary>
    public const string ShopPagePattern = "/ct/shop/";

    /// <summary>검색 결과 목록의 매장 이름</summary>
    public const string SearchResultTitle = "p";

    /// <summary>검색 결과 화면에 뜨는 광고 팝업의 닫기 버튼</summary>
    public const string PopupCloseButton = "button[aria-label='닫기']:visible";

    /// <summary>검색 결과를 누르면 주소에 붙는 매장 ID</summary>
    public const string ShopRefQueryPattern = @"selectedShopRef=([^&]+)";

    /// <summary>매장 페이지의 예약 버튼</summary>
    public const string ReserveButtonText = "예약하기";

    /// <summary>매장 이름</summary>
    public const string ShopTitle = "h1";

    /// <summary>예약 매장에 있는 섹션 제목</summary>
    public const string ReservationSectionTitle = "h2:text-is('예약')";

    /// <summary>웨이팅 매장에 있는 섹션 제목 ("웨이팅", "기다림 없이 웨이팅" 등 매장마다 다르다)</summary>
    public const string WaitingSectionTitle = "h2:has-text('웨이팅')";

    /// <summary>예약 오픈 일정 섹션 ("11월 1일 오전 9:00 / 11월 1일 ~ 1월 31일 예약이 가능합니다.")</summary>
    public const string OpenScheduleSection = "section:has(h3:text-is('예약 오픈 일정'))";

    /// <summary>예약 오픈 일시 문구 패턴</summary>
    public const string OpenSchedulePattern = @"(\d{1,2})월\s*(\d{1,2})일\s*(오전|오후)\s*(\d{1,2}):(\d{2})";

    /// <summary>예약 가능 기간 문구 패턴</summary>
    public const string ReservablePeriodPattern = @"[^\n]*예약이 가능합니다\.?";

    /// <summary>웨이팅 섹션의 현재 상태 항목 ("매장 식사 3팀 웨이팅 마감")</summary>
    public const string WaitingStatusItem = "section:has(h2:has-text('웨이팅')) li";

    /// <summary>화면 하단 고정 영역의 주 버튼 (예약하기 / 웨이팅하기 / 웨이팅 마감)</summary>
    public const string DockButton = "#dock button:has-text('예약'), #dock button:has-text('웨이팅'), #dock button:has-text('줄서기')";

    /// <summary>로그인하지 않은 상태에서 예약/웨이팅을 누르면 뜨는 로그인 창</summary>
    public const string LoginSheetText = "카카오로 시작";

    /// <summary>달력 상단의 "2026년 10월" 영역</summary>
    public const string CalendarHeader = ".custom-nav-center";

    /// <summary>달력 제목이 다 그려졌는지 확인하는 패턴</summary>
    public const string CalendarHeaderTextPattern = @"\d{4}년\s*\d{1,2}월";

    /// <summary>달력 다음 달 버튼</summary>
    public const string NextMonthButton = "button.custom-next";

    /// <summary>이번 달에 속하면서 선택 가능한 날짜 칸 (앞뒤 달 달력도 화면 밖에 함께 그려져 있다)</summary>
    public const string SelectableCalendarDay = ".mbsc-calendar-day:not(.mbsc-disabled):not(.mbsc-calendar-day-outer)";

    /// <summary>인원 선택 라디오 버튼 ({0} = 인원수)</summary>
    public const string PartySizeLabelFormat = "label:has(input[name='personCount'][value='{0}'])";

    /// <summary>예약 가능한 시간 슬롯 버튼 (같은 시간의 숨겨진 복사본이 있어 보이는 것만 찾는다)</summary>
    public const string AvailableSlotButton = "button[aria-disabled='false']:visible";

    /// <summary>예약 마감 여부와 상관없이 모든 시간 슬롯 버튼 (추천 시간 조회용)</summary>
    public const string AnySlotButton = "button[aria-disabled]";

    /// <summary>시간 슬롯 표기 패턴 ("오후 6:00" 또는 "18:00")</summary>
    public const string SlotLabelPattern = @"^\s*(?:(오전|오후)\s*)?(\d{1,2}):(\d{2})\s*$";

    /// <summary>시간 선택 후 나오는 테이블 타입 등 사전 선택 시트의 선택지</summary>
    public const string PreOptionRadio = ".drawer-box [role='radio'][aria-disabled='false']";

    /// <summary>사전 선택 시트에서 이미 선택된 항목</summary>
    public const string PreOptionChecked = ".drawer-box [role='radio'][aria-checked='true']";

    /// <summary>시간 선택 후 다음 화면으로 넘어가는 버튼 (결제/확정 버튼은 누르지 않는다)</summary>
    public const string NextButton = "button:text-is('다음'), button:text-is('확인')";

    // ── 웨이팅 등록 ──
    // 용가회전훠궈(로그인 상태)에서 확인한 흐름: 웨이팅하기 → /waiting 페이지
    //   (도착인증 안내 팝업) → 방문 인원 선택(성인 −/+) → 다음 → 테이블 선택(인원에 맞는 것 자동 선택) → 다음 → 웨이팅 등록하기

    /// <summary>웨이팅 진행 중 누를 버튼 문구</summary>
    public const string WaitingStepButtonPattern = @"^\s*(다음|확인|웨이팅\s*등록(하기)?|등록(하기)?|웨이팅\s*하기|(원격\s*)?줄서기(\s*등록)?)\s*$";

    /// <summary>웨이팅 페이지에 들어가면 뜨는 안내 팝업(도착인증 등)의 닫기 버튼 (문구 없는 X 버튼)</summary>
    public const string NoticePopupButton = "[role=dialog] button:visible";

    /// <summary>인원 수 조절 영역 (−, 숫자 input, + 로 구성)</summary>
    public const string AnyCounter = ".amount-counter";

    /// <summary>조절 영역이 속한 줄의 이름("성인", "유아", "유아용 의자")을 읽는 스크립트</summary>
    public const string CounterLabelScript = "el => (el.closest('li')?.innerText ?? '').replace(/[-+└ㄴ\\d\\s]/g, '')";

    /// <summary>테이블 타입 라디오 (인원에 맞는 것이 미리 선택되어 나온다)</summary>
    public const string WaitingTableRadio = "input[name='table']";

    /// <summary>선택 가능한 테이블 타입 라벨</summary>
    public const string WaitingTableEnabledLabel = "label:has(input[name='table']:not([disabled]))";

    /// <summary>화면에 떠 있는 팝업 (확인 팝업이 있으면 그 안의 버튼을 우선 누른다)</summary>
    public const string VisibleDialog = "[role=dialog]:visible";

    /// <summary>
    /// 확인 팝업의 체크하지 않은 동의 체크박스 라벨.
    /// 예: '웨이팅 등록하기' → "도착인증을 하지 않으면 … ☐ 위 내용에 동의합니다. [닫기] [웨이팅 등록하기(비활성)]"
    /// </summary>
    public const string UncheckedConsentLabel = "[role=dialog] label:has(input[type=checkbox]:not(:checked))";

    /// <summary>화면 상단 제목 (단계가 바뀌었는지 확인용)</summary>
    public const string PageHeader = "header";

    /// <summary>웨이팅 등록 완료 화면 문구</summary>
    public const string WaitingDonePattern = @"등록\s*완료|등록되었|대기\s*번호|내\s*순서|웨이팅\s*중";

    /// <summary>약관 전체 동의</summary>
    public const string AgreeAllPattern = @"^\s*(전체|모두)\s*동의";
}
