namespace CatchTableReservation;

/// <summary>
/// 오픈을 기다리는 방식
/// </summary>
public enum WatchMode
{
    /// <summary>정해진 오픈 시각부터 재시도 시간 동안 빠르게 시도</summary>
    FixedTime,

    /// <summary>예상 오픈 시각 앞뒤 범위를 감시 (예상 시각 근처만 빠르게)</summary>
    Range,

    /// <summary>시작 즉시 종료 시각까지 일정 간격으로 감시</summary>
    Continuous,
}

/// <summary>
/// 사용자가 입력한 예약 조건
/// </summary>
public sealed class ReservationConfig
{
    /// <summary>검색할 업체명</summary>
    public required string ShopName { get; init; }

    /// <summary>매장 페이지 URL (입력하면 검색을 건너뛴다)</summary>
    public string? ShopUrl { get; init; }

    /// <summary>성인 수</summary>
    public required int Adults { get; init; }

    /// <summary>유아 수</summary>
    public required int Infants { get; init; }

    /// <summary>유아용 의자 수 (유아 수 이하)</summary>
    public required int HighChairs { get; init; }

    /// <summary>총 인원 (성인 + 유아). 총 인원만 받는 매장, 유아 칸이 없는 매장에서 쓴다.</summary>
    public int PartySize => Adults + Infants;

    public required DateOnly ReservationDate { get; init; }

    /// <summary>희망 시간 (앞에 있을수록 우선). 웨이팅 매장은 비워 둔다.</summary>
    public required IReadOnlyList<TimeOnly> PreferredTimes { get; init; }

    public required WatchMode WatchMode { get; init; }

    /// <summary>예약/웨이팅 오픈 시각 (한국 시간). 범위 감시에서는 예상 시각, 상시 감시에서는 쓰지 않는다.</summary>
    public required DateTime OpenTime { get; init; }

    /// <summary>[정해진 시각] 오픈 후 재시도할 시간(초)</summary>
    public required int RetrySeconds { get; init; }

    /// <summary>[범위 감시] 예상 시각 앞뒤로 감시할 범위(분)</summary>
    public required int RangeMinutes { get; init; }

    /// <summary>[상시 감시] 감시를 끝낼 시각</summary>
    public required DateTime EndTime { get; init; }

    /// <summary>[범위/상시 감시] 예상 시각 근처가 아닐 때 확인 간격(초)</summary>
    public required int PollSeconds { get; init; }

    /// <summary>웨이팅 테스트: 마지막 등록 버튼 직전에서 멈춘다</summary>
    public bool WaitingDryRun { get; init; }
}
