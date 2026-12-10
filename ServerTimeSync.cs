namespace CatchTableReservation;

/// <summary>
/// 캐치테이블 서버 응답의 Date 헤더로 PC 시계와의 오차를 계산한다.
/// </summary>
public sealed class ServerTimeSync : IDisposable
{
    private static readonly Uri ServerUri = new("https://app.catchtable.co.kr/");
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };

    /// <summary>서버 시각 - PC 시각</summary>
    public TimeSpan Offset { get; private set; }

    /// <summary>서버 기준 현재 시각</summary>
    public DateTime Now => DateTime.Now + Offset;

    /// <summary>
    /// Date 헤더는 초 단위라서, 초가 바뀌는 순간을 잡아 밀리초 단위 오차를 구한다.
    /// </summary>
    public async Task<TimeSpan> SyncAsync(CancellationToken ct)
    {
        DateTimeOffset? previous = null;
        var deadline = DateTime.UtcNow + SyncTimeout;

        while (DateTime.UtcNow < deadline)
        {
            var (serverTime, localTime) = await RequestServerTimeAsync(ct);
            if (previous is not null && serverTime > previous)
            {
                Offset = serverTime.LocalDateTime - localTime;
                return Offset;
            }

            previous = serverTime;
            await Task.Delay(PollInterval, ct);
        }

        throw new InvalidOperationException("서버 Date 헤더가 갱신되지 않아 시간을 동기화하지 못했습니다.");
    }

    private async Task<(DateTimeOffset ServerTime, DateTime LocalTime)> RequestServerTimeAsync(CancellationToken ct)
    {
        // 캐시된 응답의 Date 헤더를 피하기 위해 매번 다른 쿼리를 붙인다
        using var request = new HttpRequestMessage(HttpMethod.Head, new Uri(ServerUri, $"?_={Guid.NewGuid():N}"));
        request.Headers.CacheControl = new() { NoCache = true };

        var sentAt = DateTime.Now;
        using var response = await _http.SendAsync(request, ct);
        var receivedAt = DateTime.Now;

        var serverTime = response.Headers.Date
            ?? throw new InvalidOperationException("서버 응답에 Date 헤더가 없습니다.");

        // 요청 왕복 시간의 중간 지점을 서버가 응답한 시각으로 본다
        return (serverTime, sentAt + (receivedAt - sentAt) / 2);
    }

    public void Dispose() => _http.Dispose();
}
