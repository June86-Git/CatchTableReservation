using System.Text.Json;
using Microsoft.Playwright;

namespace CatchTableReservation;

/// <summary>
/// 자동완성 추천 매장
/// </summary>
public sealed record ShopSuggestion(string Code, string Name, string? Address)
{
    public string Url => $"https://app.catchtable.co.kr/ct/shop/{Code}";

    public override string ToString() => string.IsNullOrEmpty(Address) ? Name : $"{Name}  ·  {Address}";
}

/// <summary>
/// 매장 운영 방식 (매장 정보 API의 serviceTypes: VISIT_RESERVATION / WAITING / REMOTE_WAITING)
/// </summary>
public sealed record ShopServices(string ShopRef, bool HasReservation, bool HasWaiting, bool HasRemoteWaiting);

/// <summary>
/// 웨이팅 현재 상태
/// </summary>
public sealed record WaitingStatus(bool IsAvailable, string? DisabledReason, DateTime? OperationStart, DateTime? OperationEnd);

/// <summary>
/// API 응답이 실패했을 때
/// </summary>
public sealed class CatchTableApiException(string message) : Exception(message);

/// <summary>
/// 캐치테이블 웹이 쓰는 조회 API를 호출한다.
/// 브라우저 밖에서 직접 부르면 보안 장치에 막히므로, 열려 있는 캐치테이블 페이지 안에서 웹과 같은 방식으로 요청한다.
/// </summary>
internal static class CatchTableApi
{
    private const string ApiBase = "https://ct-api.catchtable.co.kr";
    private const int MaxSuggestions = 10;

    // 결과를 JSON 문자열로 돌려받아 C#에서 파싱한다
    private const string FetchScript = """
        async ([url, method, body]) => {
          const res = await fetch(url, {
            method,
            credentials: 'include',
            headers: { 'content-type': 'application/json', 'x-requested-with': 'XMLHttpRequest' },
            body: body ?? undefined,
          });
          return JSON.stringify({ status: res.status, text: await res.text() });
        }
        """;

    /// <summary>업체명 일부(한두 글자도 가능)로 추천 매장을 찾는다.</summary>
    public static async Task<IReadOnlyList<ShopSuggestion>> AutocompleteAsync(IPage page, string query)
    {
        var body = JsonSerializer.Serialize(new { query });
        var data = await SendAsync(page, "POST", "/api/v5/autocomplete/_list", body);
        if (!data.TryGetProperty("shops", out var shops) || shops.ValueKind != JsonValueKind.Array) return [];

        return shops.EnumerateArray()
            .Select(shop => new ShopSuggestion(
                shop.GetProperty("code").GetString() ?? "",
                shop.GetProperty("label").GetString() ?? "",
                shop.TryGetProperty("subLabel", out var address) ? address.GetString() : null))
            .Where(shop => shop.Code.Length > 0)
            .Take(MaxSuggestions)
            .ToList();
    }

    /// <summary>매장 주소의 별칭(예: ramengurakbu)으로 API용 매장 ID를 구한다.</summary>
    public static async Task<string> GetShopRefAsync(IPage page, string alias) =>
        (await GetShopServicesAsync(page, alias)).ShopRef;

    /// <summary>매장 ID와 운영 방식(예약/웨이팅/원격 줄서기)을 조회한다.</summary>
    public static async Task<ShopServices> GetShopServicesAsync(IPage page, string alias)
    {
        var data = await SendAsync(page, "GET", $"/api/display/v2/shops/{Uri.EscapeDataString(alias)}", null);
        var shopRef = data.GetProperty("shopRef").GetString()
            ?? throw new CatchTableApiException("매장 ID(shopRef)가 응답에 없습니다.");
        var types = data.GetProperty("serviceTypes").EnumerateArray()
            .Select(type => type.GetString() ?? "")
            .ToHashSet();

        return new ShopServices(
            shopRef,
            HasReservation: types.Any(type => type.Contains("RESERVATION", StringComparison.Ordinal)),
            HasWaiting: types.Contains("WAITING") || types.Contains("REMOTE_WAITING"),
            HasRemoteWaiting: types.Contains("REMOTE_WAITING"));
    }

    /// <summary>웨이팅을 지금 받는지와 오늘 운영 시간을 조회한다.</summary>
    public static async Task<WaitingStatus> GetWaitingStatusAsync(IPage page, string shopRef)
    {
        var data = await SendAsync(page, "GET", $"/reservation-api/v1/waiting-shops/{shopRef}?withTable=true&withWaitingsStatus=true", null);
        var info = data.GetProperty("tableStatus").GetProperty("operationInfo");
        return new WaitingStatus(
            info.GetProperty("isWaitingAvailable").GetBoolean(),
            info.TryGetProperty("waitingDisabledReason", out var reason) ? reason.GetString() : null,
            ReadEpochMs(info, "operationStartDateTime"),
            ReadEpochMs(info, "operationEndDateTime"));
    }

    /// <summary>
    /// 이 매장에 내 웨이팅이 등록되어 있는지 조회한다 (마이다이닝 화면이 쓰는 API 두 개).
    /// - 진행 중 웨이팅(waitings/statuses)에 이 매장 ID가 있거나
    /// - 예정 목록(reservations/_list PLANNED)에 이 매장의 웨이팅이 있으면 true.
    /// 진행 중 웨이팅 응답 형식을 알아볼 수 없으면 예외를 던진다 (판단 불가).
    /// </summary>
    public static async Task<bool> HasActiveWaitingAsync(IPage page, string shopRef)
    {
        var statuses = await SendAsync(page, "GET", "/reservation-api/v1/waitings/statuses?includeSitting=true", null);
        var waitings = statuses.GetProperty("waitings");
        if (waitings.GetArrayLength() > 0)
        {
            var raw = waitings.GetRawText();
            if (raw.Contains(shopRef, StringComparison.Ordinal)) return true;
            // 다른 매장의 웨이팅인지 알 수 없는 형식이면 판단하지 않는다
            if (!raw.Contains("shopRef", StringComparison.OrdinalIgnoreCase))
            {
                throw new CatchTableApiException("진행 중 웨이팅 응답에서 매장 ID를 찾을 수 없습니다.");
            }
        }

        var planned = await SendAsync(page, "GET", "/api/v4/user/reservations/_list?statusGroup=PLANNED&sortCode=ASC&size=50", null);
        return planned.GetProperty("items").EnumerateArray().Any(item =>
            item.GetProperty("reservationType").GetString() == "WAITING"
            && item.GetProperty("shop").GetProperty("shopRef").GetString() == shopRef);
    }

    /// <summary>요일별 기본 운영 시작 시각을 조회한다. 휴무일이거나 정보가 없으면 null.</summary>
    public static async Task<TimeOnly?> GetWeeklyStartTimeAsync(IPage page, string shopRef, DayOfWeek day)
    {
        var data = await SendAsync(page, "GET", $"/reservation-api/v1/waiting-shops/{shopRef}/weekly-operation-info", null);
        foreach (var item in data.GetProperty("weeklyOperationInfo").EnumerateArray())
        {
            // operationDay: 0=일요일 ~ 6=토요일
            if (item.GetProperty("operationDay").GetInt32() != (int)day) continue;
            if (item.GetProperty("isClosedDay").GetBoolean()) return null;
            return TimeOnly.TryParse(item.GetProperty("operationStartTime").GetString(), out var start) ? start : null;
        }

        return null;
    }

    /// <summary>페이지 주소(/ct/shop/{별칭})에서 매장 별칭을 꺼낸다.</summary>
    public static string ShopAliasFromUrl(string url)
    {
        var path = new Uri(url).AbsolutePath;
        const string prefix = "/ct/shop/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new CatchTableApiException($"매장 페이지 주소가 아닙니다: {url}");
        }

        return path[prefix.Length..].Split('/')[0];
    }

    private static DateTime? ReadEpochMs(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? DateTimeOffset.FromUnixTimeMilliseconds(value.GetInt64()).LocalDateTime
            : null;

    /// <summary>
    /// 페이지 안에서 요청을 보내고 응답의 data 부분을 돌려준다. 200이 아니면 예외를 던진다.
    /// </summary>
    private static async Task<JsonElement> SendAsync(IPage page, string method, string path, string? body)
    {
        var raw = await page.EvaluateAsync<string>(FetchScript, new object?[] { ApiBase + path, method, body });
        using var envelope = JsonDocument.Parse(raw);
        var status = envelope.RootElement.GetProperty("status").GetInt32();
        var text = envelope.RootElement.GetProperty("text").GetString() ?? "";
        if (status != 200)
        {
            throw new CatchTableApiException($"API 응답 {status}: {path}");
        }

        // 대부분의 API는 {"data": ...}로 감싸서 주지만, 매장 정보 API처럼 본문을 바로 주는 것도 있다
        using var response = JsonDocument.Parse(text);
        var root = response.RootElement;
        if (!root.TryGetProperty("data", out var data))
        {
            return root.Clone();
        }

        if (data.ValueKind == JsonValueKind.Null)
        {
            throw new CatchTableApiException($"API 응답의 data가 비어 있습니다: {path}");
        }

        // JsonDocument를 닫아도 쓸 수 있도록 복제해서 돌려준다
        return data.Clone();
    }
}
