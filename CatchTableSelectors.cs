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

    // ── 웨이팅 등록 (화면 판단 → 행동, ScreenStepper) ──
    // 매장마다 팝업/단계가 달라서 정해진 순서 대신 버튼·팝업 문구로 지금 할 일을 정한다.
    // 처음 보는 문구 때문에 막히면 로그 폴더의 snapshots에 저장된 화면을 보고 아래 목록에 추가한다.
    // 확인한 흐름(용가회전훠궈): 웨이팅하기 → /waiting 페이지 → (도착인증 안내 팝업) → 방문 인원(성인 −/+) → 다음
    //   → 테이블 선택 → 다음 → 웨이팅 등록하기 → 확인 팝업(☐ 위 내용에 동의합니다, [닫기] [웨이팅 등록하기])
    // 확인한 흐름(멘큐단): … 웨이팅 등록하기 → 알림톡 안내 팝업(☐ 꼭 확인하고 응답할게요, [다음에 웨이팅하기] [확인(체크 전 비활성)])

    /// <summary>실제로 등록(신청)하는 버튼. 테스트 모드는 이 버튼 직전에서 멈추고, 누른 뒤 실패하면 중복 등록을 막기 위해 멈춘다.</summary>
    public const string RegisterButtonPattern = @"^((웨이팅|원격|온라인)\s*)*(등록|신청|줄서기)(\s*(등록|신청))?(\s*하기)?$|^((원격|온라인)\s*)?웨이팅\s*하기$";

    /// <summary>다음 단계로 넘어가는 버튼</summary>
    public const string NextStepButtonPattern = @"^(다음|계속(\s*하기)?|(선택|입력)\s*완료|동의하고\s*(계속|진행)(\s*하기)?)$";

    /// <summary>'확인' 버튼. 안내 팝업에서는 닫기로, 입력 화면·등록 확인 질문에서는 등록 버튼으로 본다.</summary>
    public const string ConfirmButtonPattern = @"^확인$";

    /// <summary>안내 팝업을 닫는 버튼</summary>
    public const string DismissButtonPattern = @"^(닫기|close|x|다음에(\s*(할게요|하기))?|나중에(\s*하기)?|괜찮아요|아니요|아니오|건너뛰기|skip|((오늘|하루|오늘\s*하루|\d+\s*일)(\s*동안)?\s*)?(그만\s*|다시\s*)?보지\s*않기)$";

    /// <summary>안내 팝업의 '취소' 버튼 (다른 닫기 버튼이 없을 때만 누른다)</summary>
    public const string CancelButtonPattern = @"^취소$";

    /// <summary>절대 누르지 않는 버튼 (등록 취소, 결제, 외부 앱 이동 등)</summary>
    public const string DangerButtonPattern = @"다음에\s*웨이팅|취소하기|(웨이팅|등록|줄서기)\s*취소|결제|예약금|삭제|로그아웃|탈퇴|앱\s*(열기|으로|설치|다운)|전화|공유";

    /// <summary>등록 확인 질문 팝업 문구 ("웨이팅을 등록하시겠습니까?" → [확인]이 등록 버튼)</summary>
    public const string RegisterQuestionPattern = @"(등록|신청|줄서기)[^.?!]{0,20}(하시겠|할까요|진행)";

    /// <summary>오류로 보이는 팝업 문구 (로그 표시용, 같은 팝업이 반복되면 실패로 처리)</summary>
    public const string ErrorPopupPattern = @"불가|초과|이미|마감|실패|오류|할\s*수\s*없|제한|종료|만료";

    /// <summary>등록되지 않았음이 분명해 처음부터 다시 시도해도 되는 오류 팝업 문구 ("웨이팅 시간이 만료되었습니다" 등)</summary>
    public const string RetryablePopupPattern = @"만료|시간\s*초과|다시\s*시도";

    /// <summary>약관 전체 동의</summary>
    public const string AgreeAllPattern = @"^\s*(전체|모두)\s*동의";

    /// <summary>체크해야 하는 동의 항목 ("위 내용에 동의합니다", "[필수] 개인정보 수집 동의" 등)</summary>
    public const string ConsentPattern = @"동의|확인했|확인하고|확인할게|응답할게|숙지|읽었";

    /// <summary>체크하지 않는 선택 동의 항목</summary>
    public const string OptionalConsentPattern = @"[(\[]\s*선택\s*[)\]]|마케팅|광고|혜택";

    /// <summary>인원 라디오 그룹 이름 (인원은 설정값으로 고르므로 '첫 항목 고르기'에서 뺀다)</summary>
    public const string PartySizeRadioName = "personCount";

    /// <summary>인원 수 조절 영역 (−, 숫자 input, + 로 구성)</summary>
    public const string AnyCounter = ".amount-counter";

    /// <summary>조절 영역이 속한 줄의 이름("성인", "유아", "유아용 의자")을 읽는 스크립트</summary>
    public const string CounterLabelScript = "el => (el.closest('li')?.innerText ?? '').replace(/[-+└ㄴ\\d\\s]/g, '')";

    /// <summary>화면 하단 고정 영역 (매장 페이지에서는 이 안의 버튼을 진행 버튼으로 보지 않는다)</summary>
    public const string Dock = "#dock";

    /// <summary>화면 상단 제목 (단계가 바뀌었는지 확인용)</summary>
    public const string PageHeader = "header";

    /// <summary>명시적인 팝업 요소 (role이 없는 팝업은 버튼을 덮고 있는지로 찾는다)</summary>
    public const string ModalElement = "[role=dialog], [role=alertdialog], [aria-modal=true]";

    /// <summary>웨이팅 등록 완료 화면 문구 (누르기 전보다 늘어났을 때만 완료로 본다)</summary>
    public const string WaitingDonePattern = @"등록\s*완료|등록되었|대기\s*번호|내\s*순서|웨이팅\s*중";

    /// <summary>브라우저 기본 알림창(confirm)에서 '취소'를 눌러야 하는 문구 (그 외에는 수락)</summary>
    public const string CancelDialogPattern = @"취소|삭제|탈퇴|로그아웃";
}
