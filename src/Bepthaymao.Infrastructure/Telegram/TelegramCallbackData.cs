using System.Globalization;

namespace Bepthaymao.Infrastructure.Telegram;

public enum TelegramOrderAction
{
    Accept,
    CancelMenu,
    Cancel,
    Back,
    ConfirmPayment
}

/// <param name="Action">Hành động của nút.</param>
/// <param name="OrderId">Đơn được nút trỏ tới (chưa được tin cậy).</param>
/// <param name="ReasonCode">Chỉ có với <see cref="TelegramOrderAction.Cancel"/>; giá trị <c>CancelReasonCode</c> từ 0 đến 3 (không gồm "Khác").</param>
public sealed record TelegramCallback(TelegramOrderAction Action, Guid OrderId, int? ReasonCode = null);

/// <summary>
/// Mã hóa <c>callback_data</c> (tối đa 64 byte): <c>a:id</c>, <c>c:id</c>, <c>x:id:mã</c>, <c>b:id</c>, <c>p:id</c>,
/// với id là Guid dạng base64url 22 ký tự. Backend không tin dữ liệu này, chỉ dùng để tìm đơn rồi kiểm quyền lại.
/// </summary>
public static class TelegramCallbackData
{
    public const int MaxReasonCode = 3;

    public static string Encode(TelegramOrderAction action, Guid orderId, int? reasonCode = null) => action switch
    {
        TelegramOrderAction.Accept => "a:" + EncodeId(orderId),
        TelegramOrderAction.CancelMenu => "c:" + EncodeId(orderId),
        TelegramOrderAction.Back => "b:" + EncodeId(orderId),
        TelegramOrderAction.ConfirmPayment => "p:" + EncodeId(orderId),
        TelegramOrderAction.Cancel when reasonCode is >= 0 and <= MaxReasonCode =>
            "x:" + EncodeId(orderId) + ":" + reasonCode.Value.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentException("Hành động callback không hợp lệ.", nameof(action))
    };

    public static TelegramCallback? Decode(string? data)
    {
        if (string.IsNullOrEmpty(data) || data.Length > 64 || data.Length < 24 || data[1] != ':') return null;
        string[] parts = data.Split(':');
        if (!TryDecodeId(parts[1], out Guid orderId)) return null;
        return (data[0], parts.Length) switch
        {
            ('a', 2) => new(TelegramOrderAction.Accept, orderId),
            ('c', 2) => new(TelegramOrderAction.CancelMenu, orderId),
            ('b', 2) => new(TelegramOrderAction.Back, orderId),
            ('p', 2) => new(TelegramOrderAction.ConfirmPayment, orderId),
            ('x', 3) when int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int code) && code <= MaxReasonCode =>
                new(TelegramOrderAction.Cancel, orderId, code),
            _ => null
        };
    }

    private static string EncodeId(Guid id) =>
        Convert.ToBase64String(id.ToByteArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeId(string text, out Guid id)
    {
        id = Guid.Empty;
        if (text.Length != 22) return false;
        string padded = text.Replace('-', '+').Replace('_', '/') + "==";
        byte[] bytes = new byte[16];
        if (!Convert.TryFromBase64String(padded, bytes, out int written) || written != 16) return false;
        id = new Guid(bytes);
        return id != Guid.Empty;
    }
}
