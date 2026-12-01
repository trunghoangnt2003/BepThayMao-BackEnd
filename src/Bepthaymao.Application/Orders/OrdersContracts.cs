using System.Security.Cryptography;
using System.Text;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Orders;

namespace Bepthaymao.Application.Orders;

public interface IOrderStore
{
    Task<bool> CodeExistsAsync(string code, CancellationToken cancellationToken);
    void Add(Order order);
    /// <summary>Ghi audit đổi trạng thái cùng transaction với lần đổi.</summary>
    void AddStatusChange(OrderStatusChange change);
    /// <summary>Đọc ngoài filter cho luồng công khai; người gọi phải kiểm số điện thoại.</summary>
    Task LockOrderAsync(string code, CancellationToken cancellationToken);
    Task<Order?> FindByCodeAsync(string code, CancellationToken cancellationToken);
    /// <summary>Khóa dòng đơn theo Id trong transaction đang mở (không lọc scope).</summary>
    Task LockOrderByIdAsync(Guid orderId, CancellationToken cancellationToken);
    /// <summary>Tìm đơn theo Id qua filter BranchScope kèm Items.</summary>
    Task<Order?> FindByIdAsync(Guid orderId, CancellationToken cancellationToken);
    /// <summary>Đơn đi qua filter BranchScope (Quản lý: cơ sở mình; Owner: mọi cơ sở của mình).</summary>
    Task<IReadOnlyList<Order>> ListAsync(Guid? branchId, OrderStatus? status, PaymentStatus? paymentStatus, int page, int pageSize,
        CancellationToken cancellationToken);
    /// <summary>Một trang đơn qua filter BranchScope kèm tổng số dòng khớp bộ lọc (danh sách admin).</summary>
    Task<(IReadOnlyList<Order> Items, int Total)> SearchAsync(OrderSearch search, int skip, int take, CancellationToken cancellationToken);
    /// <summary>Tên và tài khoản nhận tiền của cơ sở, đọc ngoài filter (cơ sở có thể đã tắt sau khi đặt).</summary>
    Task<IReadOnlyDictionary<Guid, OrderBranchInfo>> BranchesAsync(IEnumerable<Guid> branchIds, CancellationToken cancellationToken);
    /// <summary>Khóa advisory trong transaction đang mở (chống tạo đơn trùng, T-02-29): theo Idempotency-Key nếu có, rồi theo
    /// dấu vân tay nội dung. Thứ tự cố định khóa trước, nội dung sau nên không tạo vòng chờ.</summary>
    Task LockDedupeAsync(string dedupeHash, Guid? idempotencyKey, CancellationToken cancellationToken);
    /// <summary>Đơn đã tạo trước đó với cùng Idempotency-Key, nếu có (bất kể trạng thái).</summary>
    Task<Order?> FindByIdempotencyKeyAsync(Guid key, CancellationToken cancellationToken);
    /// <summary>Đơn PendingPayment gần nhất cùng dấu vân tay nội dung, tạo sau <paramref name="since"/>.</summary>
    Task<Order?> FindRecentPendingByDedupeHashAsync(string dedupeHash, DateTimeOffset since, CancellationToken cancellationToken);
}

public sealed record OrderBranchInfo(Guid Id, string Name, string? BankCode, string? BankAccountNo, QrProvider QrProvider = QrProvider.VietQR);

/// <summary>Dựng dữ liệu QR chuyển khoản; trả URI ảnh (data URI SVG cho VietQR).</summary>
public interface IPaymentQrService
{
    string CreateQrUrl(string bankCode, string accountNo, long amount, string transferContent, QrProvider provider = QrProvider.VietQR);
}

/// <summary>
/// Nội dung chuyển khoản của đơn. SePay chỉ nhận biến động của tài khoản VietinBank cá nhân/hộ kinh doanh khi nội dung
/// chứa <c>SEVQR</c>; mọi xác nhận tự động đều đi qua webhook SePay nên luôn thêm tiền tố, kể cả khi đổi ngân hàng.
/// </summary>
public static class PaymentTransfer
{
    public static string ContentFor(string orderCode) => "SEVQR " + orderCode;
}

public sealed record OrderItemDto(string DishName, long UnitPrice, int Quantity, long LineTotal, IReadOnlyList<OrderItemAddon>? Addons = null);

/// <summary>Bộ lọc danh sách đơn admin; mốc thời gian là UTC, <c>CreatedBefore</c> không bao gồm.</summary>
public sealed record OrderSearch(Guid? BranchId, OrderStatus? Status, PaymentStatus? PaymentStatus,
    DateTimeOffset? CreatedFrom, DateTimeOffset? CreatedBefore, string? Q);

public sealed record OrderPageDto(IReadOnlyList<OrderDto> Items, int TotalCount);

public sealed record OrderDto(Guid Id, string Code, Guid BranchId, string BranchName, OrderStatus Status, PaymentStatus PaymentStatus,
    bool IsNextDay, DateOnly DeliveryDate, double? DistanceKm, long ItemsTotal, DateTimeOffset ExpiresAt, bool LatePayment,
    IReadOnlyList<OrderItemDto> Items, DateTimeOffset CreatedAt, string? CustomerName, string? CustomerPhone, string? DeliveryAddress, string? Note,
    DateTimeOffset? PaidAt = null, CancellationKind? CancellationKind = null, bool Overpaid = false, long OverpaidAmount = 0,
    DateTimeOffset? PaidRecordedAt = null, DateTimeOffset? AcceptedAt = null, DateTimeOffset? CompletedAt = null,
    DateTimeOffset? AbandonedAlertedAt = null, CancelReasonCode? CancelReasonCode = null, string? CancelReason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? InternalNote = null);

public sealed record PaymentDto(string QrUrl, long Amount, string TransferContent, DateTimeOffset ExpiresAt);

public sealed record OrderCreatedDto(OrderDto Order, PaymentDto Payment, string ShippingNote);

public sealed record OrderTrackingDto(OrderDto Order, PaymentDto? Payment);

public static class OrderMapping
{
    public const string ShippingNote = "Phí ship trả riêng khi nhận hàng.";

    /// <summary>Thông tin khách chỉ trả cho Quản lý/Owner; khách tra cứu đã biết số điện thoại của mình.</summary>
    public static OrderDto ToDto(this Order order, string branchName, bool includeCustomer) => new(order.Id, order.Code, order.BranchId, branchName,
        order.Status, order.PaymentStatus, order.IsNextDay, order.DeliveryDate, order.DistanceKm, order.ItemsTotal, order.ExpiresAt,
        order.PaymentStatus == PaymentStatus.LatePaid,
        [.. order.Items.Select(item => new OrderItemDto(item.DishName, item.UnitPrice, item.Quantity, item.LineTotal, item.Addons))], order.CreatedAt,
        includeCustomer ? order.CustomerName : null, includeCustomer ? order.CustomerPhone : null,
        includeCustomer ? order.DeliveryAddress : null, includeCustomer ? order.Note : null,
        order.PaidAt, order.CancellationKind, order.Overpaid, includeCustomer ? order.OverpaidAmount : 0,
        order.PaidRecordedAt, order.AcceptedAt, order.CompletedAt, order.AbandonedAlertedAt,
        includeCustomer ? order.CancelReasonCode : null, includeCustomer ? order.CancelReason : null,
        includeCustomer ? order.InternalNote : null);
}

public static class PhoneNumbers
{
    /// <summary>Bỏ khoảng trắng, dấu chấm, gạch; null nếu không khớp mẫu hợp đồng <c>^(\+84|0)[0-9]{9}$</c>.</summary>
    public static string? Normalize(string? value)
    {
        if (value is null) return null;
        string compact = new([.. value.Where(character => character is not (' ' or '.' or '-'))]);
        bool valid = compact.StartsWith("+84", StringComparison.Ordinal)
            ? compact.Length == 12 && compact[3..].All(char.IsAsciiDigit)
            : compact.Length == 10 && compact[0] == '0' && compact.All(char.IsAsciiDigit);
        return valid ? compact : null;
    }

    /// <summary>So sánh thời gian hằng, coi +84xxx và 0xxx là một.</summary>
    public static bool SameNumber(string? left, string? right)
    {
        static string Local(string value) => value.StartsWith("+84", StringComparison.Ordinal) ? "0" + value[3..] : value;
        string? a = Normalize(left);
        string? b = Normalize(right);
        if (a is null || b is null) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Local(a)), Encoding.ASCII.GetBytes(Local(b)));
    }
}

public static class OpeningHours
{
    private static readonly TimeZoneInfo _vietnam = ResolveVietnam();

    public static DateTimeOffset ToLocal(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, _vietnam);

    /// <summary>Hai mốc tính trong giờ, không qua nửa đêm (W7, SC-003).</summary>
    public static bool IsOpen(TimeOnly open, TimeOnly close, DateTimeOffset utcNow)
    {
        TimeOnly now = TimeOnly.FromDateTime(ToLocal(utcNow).DateTime);
        TimeOnly minute = new(now.Hour, now.Minute);
        return minute >= open && minute <= close;
    }

    /// <summary>Ngày giao: trước giờ mở là hôm nay, sau giờ đóng là hôm sau.</summary>
    public static DateOnly DeliveryDate(TimeOnly open, TimeOnly close, DateTimeOffset utcNow)
    {
        DateTime local = ToLocal(utcNow).DateTime;
        DateOnly today = DateOnly.FromDateTime(local);
        return TimeOnly.FromDateTime(local) > close && !IsOpen(open, close, utcNow) ? today.AddDays(1) : today;
    }

    private static TimeZoneInfo ResolveVietnam()
    {
        foreach (string id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? zone)) return zone;
        return TimeZoneInfo.CreateCustomTimeZone("UTC+7", TimeSpan.FromHours(7), "UTC+7", "UTC+7");
    }
}

public static class Distance
{
    private const double _earthRadiusKm = 6371.0088;

    public static double HaversineKm(double lat1, double lng1, double lat2, double lng2)
    {
        static double Radians(double degrees) => degrees * Math.PI / 180;
        double dLat = Radians(lat2 - lat1);
        double dLng = Radians(lng2 - lng1);
        double a = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(Radians(lat1)) * Math.Cos(Radians(lat2)) * Math.Pow(Math.Sin(dLng / 2), 2);
        return Math.Round(_earthRadiusKm * 2 * Math.Asin(Math.Min(1, Math.Sqrt(a))), 1);
    }
}

/// <summary>Dấu vân tay nội dung đơn để chống trùng (T-02-29): cùng khách, cơ sở, món/số lượng → cùng hash.</summary>
public static class OrderDedupe
{
    public static string ComputeHash(string normalizedPhone, Guid branchId, IReadOnlyList<CreateOrderItemData> items)
    {
        string itemsPart = string.Join(',', items.GroupBy(item => (item.DishId, Addons: item.AddonKey()))
            .OrderBy(group => group.Key.DishId).ThenBy(group => group.Key.Addons, StringComparer.Ordinal)
            .Select(group => group.Key.Addons.Length == 0
                ? $"{group.Key.DishId}:{group.Sum(item => item.Quantity)}"
                : $"{group.Key.DishId}:{group.Sum(item => item.Quantity)}[{group.Key.Addons}]"));
        string fingerprint = $"{normalizedPhone}|{branchId}|{itemsPart}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
    }
}

public static class OrderCodes
{
    /// <summary>Bảng ký tự không nhầm lẫn (bỏ 0, 1, I, L, O).</summary>
    private const string _alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public static string Next() => "BTM" + new string([.. Enumerable.Range(0, 6).Select(_ => _alphabet[RandomNumberGenerator.GetInt32(_alphabet.Length)])]);

    public static string Normalize(string? code) => (code ?? "").Trim().ToUpperInvariant();
}
