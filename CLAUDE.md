# CatchTableReservation

캐치테이블(https://app.catchtable.co.kr) 예약 오픈 시각에 맞춰 원하는 매장/인원/시간 슬롯을 자동으로 잡는 WinForms 프로그램.
결제(예약금)는 자동화하지 않고, 결제 직전 화면에서 멈춘 뒤 사용자가 직접 진행한다.

## 기술 스택
- .NET 9 (`net9.0-windows`), WinForms (디자이너 없이 코드로 UI 구성)
- Microsoft.Playwright (Chromium 브라우저 자동화)

## 빌드 / 실행
```
dotnet build
dotnet run
```
- 배포: `dotnet publish -c Release` → `bin\Release\net9.0-windows\win-x64\publish\CatchTableReservation.exe` 하나 (약 212MB, .NET 런타임 + Playwright 드라이버 포함). 첫 실행 때 `%TEMP%\.net\CatchTableReservation`에 풀려서 15초 정도 걸리고, 이후 2~5초.
- Chromium은 브라우저를 처음 열 때 `Microsoft.Playwright.Program.Main(["install", "chromium"])`으로 자동 설치된다.
- 로그인 세션은 `%LOCALAPPDATA%\CatchTableReservation\browser-profile`에 저장된다.

## 파일 구조
- `Program.cs` — 진입점
- `MainForm.cs` — 입력 화면, [매장 조회] 추천 표시, 서버 시각/카운트다운, 로그
- `ReservationConfig.cs` — 예약 조건 모델
- `ShopInfo.cs` — 매장 조회 결과 모델, `ShopType`(예약/웨이팅)
- `ReservationRunner.cs` — 전체 흐름 (시간 동기화 → 매장 유형 자동 판단 → 감시 시작 60초 전 매장 재이동 → 감시 구간 동안 시도)
  - 감시 방식(`WatchMode`): 정해진 시각 / 예상 시각 ± 범위 / 상시 감시. 모두 "감시 구간 + 빠른 확인 구간(0.5초)"으로 바꿔 같은 반복문으로 처리한다.
- `ServerTimeSync.cs` — 서버 `Date` 헤더로 PC 시계 오차 계산
- `CatchTableBot.cs` — 브라우저 수명 관리, 매장 검색, 예약 흐름 (날짜/인원/시간 선택, 다음 단계 이동)
- `WaitingFlow.cs` — 웨이팅 등록 흐름 (용가회전훠궈 강남점에서 로그인 상태로 등록 직전까지 확인)
- `ShopInspector.cs` — 매장 조회 (예약/웨이팅 여부, 예약 오픈 일정, 시간 슬롯)
- `PageHelpers.cs` — 여러 흐름에서 함께 쓰는 화면 조작
- `CatchTableApi.cs` — 캐치테이블 조회 API (자동완성, 매장 ID, 웨이팅 상태, 요일별 운영 시간). 브라우저 밖 직접 호출은 403이라 열린 페이지 안에서 `fetch`로 부른다.
- `CatchTableSelectors.cs` — 화면 selector 모음. 사이트 화면이 바뀌면 여기를 수정한다.

## 사이트 동작 메모
- 자동화 브라우저에서 메인(`/`)은 오류 팝업이 뜬다. 검색은 `/ct/search/total`에서 시작한다.
- 검색어가 자동완성과 일치하면 지도 화면을 잠깐 거쳐 매장 페이지로 가고, 아니면 지도 결과(`/search-map`)에 머문다.
- 달력은 Mobiscroll이며 앞뒤 달이 화면 밖에 함께 그려진다. 시간 슬롯은 숨겨진 복사본이 있는 캐러셀이라 클릭 이벤트를 직접 보낸다.
- 비로그인 상태에서 웨이팅하기를 누르면 바로 로그인 창이 뜬다.
- 매장 유형은 매장 정보 API(`/api/display/v2/shops/{별칭}`)의 `serviceTypes`로 판단한다 (`VISIT_RESERVATION` / `WAITING` / `REMOTE_WAITING`). 섹션 제목은 "기다림 없이 웨이팅"처럼 매장마다 달라서 보조로만 쓴다.
- 로그인 상태의 웨이팅 흐름: 웨이팅하기 → `/ct/shop/{별칭}/waiting` 페이지 → (도착인증 등 안내 팝업, 늦게 뜰 수 있음) → 방문 인원 선택(`.amount-counter` −/+, `input[name='성인-count']`) → 다음 → 테이블 선택(`input[name='table']`, 인원에 맞는 것 자동 선택) → 다음 → 웨이팅 등록하기 → **확인 팝업**("도착인증을 하지 않으면…", ☐ 위 내용에 동의합니다, [닫기] [웨이팅 등록하기(체크 전 비활성)]) → 체크 후 팝업의 **웨이팅 등록하기**에서 실제 등록. 등록 완료 화면은 아직 실제로 확인하지 못했다.
- 테스트 모드는 첫 번째 '웨이팅 등록하기' 직전에서 멈춘다 (매장에 따라 첫 버튼에서 바로 등록될 수 있어서). 그래서 확인 팝업 단계는 테스트 모드로는 보이지 않는다.
- 인원 입력 규칙 (사용자 요청): 성인/유아/유아용 의자를 따로 입력받는다. 세 칸이 모두 있으면 각각 입력, 의자 칸이 없거나 막혀 있으면 성인+유아만 입력하고 진행, 유아 칸이 없거나 총 인원만 받는 매장은 성인+유아 합계(`PartySize`)를 입력한다. 의자는 유아 수만큼만 늘릴 수 있어 성인 → 유아 → 의자 순서로 맞춘다.
- 안내 팝업은 등장 애니메이션 중 클릭이 막힐 수 있어, 팝업 닫기/인원 조절/다음 클릭은 1초 제한으로 시도하고 막히면 팝업을 닫은 뒤 다시 시도한다.
- 웨이팅 열림 여부는 `reservation-api/v1/waiting-shops/{shopRef}?withWaitingsStatus=true`의 `tableStatus.operationInfo.isWaitingAvailable`로 판단한다 (마감 사유 예: `CLOSED_MANUALLY`). 새로고침(약 1.5초) 대신 이 API(약 0.1초)로 확인하고, 실패하면 새로고침 방식으로 돌아간다.
- 요청 가로채기(`RouteAsync`)는 브라우저 캐시를 꺼서 오히려 느려진다. 리소스 차단은 측정 결과 효과가 없어 적용하지 않았다.

## 규칙
- 예약은 결제/예약 확정 버튼을 자동으로 누르지 않는다. 웨이팅은 사용자 요청으로 등록 버튼까지 자동으로 누른다.
- 재시도 간격(`ReservationRunner.RetryInterval`)을 과도하게 줄이지 않는다.
- 주석, 커밋 메시지, UI 문구는 한국어로 작성한다.
