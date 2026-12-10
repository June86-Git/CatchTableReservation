namespace CatchTableReservation;

/// <summary>
/// 매장 운영 방식
/// </summary>
public enum ShopType
{
    Reservation,
    Waiting,
}

/// <summary>
/// [매장 조회]로 읽어 온 매장 정보 (추천 표시용)
/// </summary>
public sealed class ShopInfo
{
    public required string Name { get; init; }

    public required string Url { get; init; }

    public required bool HasReservation { get; init; }

    public required bool HasWaiting { get; init; }

    /// <summary>원격 줄서기(매장에 가지 않고 등록) 가능 여부</summary>
    public bool HasRemoteWaiting { get; init; }

    /// <summary>예약 오픈 일시 (페이지에 없으면 null)</summary>
    public DateTime? OpenTime { get; init; }

    /// <summary>예약 가능 기간 안내 문구 (예: "11월 1일 ~ 1월 31일 예약이 가능합니다.")</summary>
    public string? ReservablePeriod { get; init; }

    /// <summary>가까운 예약 가능 날짜에서 읽은 시간 슬롯 (참고용)</summary>
    public IReadOnlyList<TimeOnly> SlotTimes { get; init; } = [];

    /// <summary>웨이팅 현재 상태 (예: "매장 식사 3팀 웨이팅 마감")</summary>
    public string? WaitingStatus { get; init; }

    /// <summary>웨이팅 API로 읽은 오늘 운영 상태 (읽지 못하면 null)</summary>
    public WaitingStatus? WaitingToday { get; init; }

    /// <summary>추천 웨이팅 오픈 일시 (오늘 운영 시작이 지났으면 내일 같은 시각)</summary>
    public DateTime? RecommendedWaitingOpen { get; init; }

    /// <summary>추천 날짜 요일의 기본 운영 시작 시각 (오늘 실제 시각과 다를 수 있다)</summary>
    public TimeOnly? WeeklyStartTime { get; init; }
}
