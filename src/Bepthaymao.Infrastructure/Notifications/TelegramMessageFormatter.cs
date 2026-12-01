using System.Globalization;
using System.Net;
using System.Text;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Orders;

namespace Bepthaymao.Infrastructure.Notifications;

public static class TelegramMessageFormatter
{
    public static string FormatOrderPaid(Order order, Branch branch, bool restoredFromExpiry, bool latePayment)
    {
        StringBuilder sb = new();
        sb.Append("<b>ĐƠN MỚI ĐÃ THANH TOÁN — #").Append(WebUtility.HtmlEncode(order.Code)).Append("</b>\n");
        if (restoredFromExpiry || latePayment)
            sb.Append("<i>(Khôi phục / thanh toán muộn)</i>\n");
        if (order.IsNextDay)
            sb.Append("<i>(Giao ngày hôm sau)</i>\n");
        sb.Append("Cơ sở: ").Append(WebUtility.HtmlEncode(branch.Name)).Append('\n');
        sb.Append("Khách: ").Append(WebUtility.HtmlEncode(order.CustomerName))
            .Append(" — ").Append(WebUtility.HtmlEncode(order.CustomerPhone)).Append('\n');
        sb.Append("Giao tới: ").Append(WebUtility.HtmlEncode(order.DeliveryAddress)).Append('\n');
        if (!string.IsNullOrWhiteSpace(order.Note))
            sb.Append("Ghi chú: ").Append(WebUtility.HtmlEncode(order.Note)).Append('\n');
        sb.Append("Món:\n");
        foreach (OrderItem item in order.Items)
        {
            sb.Append("• ").Append(WebUtility.HtmlEncode(item.DishName))
                .Append(" x").Append(item.Quantity)
                .Append(" (").Append(FormatVnd(item.LineTotal)).Append(")\n");
            foreach (OrderItemAddon addon in item.Addons)
                sb.Append("  + ").Append(WebUtility.HtmlEncode(addon.DishName))
                    .Append(" x").Append(addon.Quantity).Append(" mỗi suất\n");
        }
        sb.Append("<b>Tổng tiền món: ").Append(FormatVnd(order.ItemsTotal)).Append("</b>");
        return sb.ToString();
    }

    public static string FormatOrderCancelled(Order order, Branch branch, string fromStatus)
    {
        StringBuilder sb = new();
        sb.Append("<b>ĐƠN ĐÃ HỦY — #").Append(WebUtility.HtmlEncode(order.Code)).Append("</b>\n");
        sb.Append("Cơ sở: ").Append(WebUtility.HtmlEncode(branch.Name)).Append('\n');
        sb.Append("Trạng thái trước: ").Append(WebUtility.HtmlEncode(fromStatus)).Append('\n');
        string reason = string.IsNullOrWhiteSpace(order.CancelReason) ? "Không có lý do" : order.CancelReason;
        sb.Append("Lý do: ").Append(WebUtility.HtmlEncode(reason));
        return sb.ToString();
    }

    public static string FormatOrderAbandoned(Order order, Branch branch, int waitedMinutes)
    {
        StringBuilder sb = new();
        sb.Append("<b>CẢNH BÁO ĐƠN CHỜ NHẬN QUÁ LÂU — #").Append(WebUtility.HtmlEncode(order.Code)).Append("</b>\n");
        sb.Append("Cơ sở: ").Append(WebUtility.HtmlEncode(branch.Name)).Append('\n');
        sb.Append("Đã chờ: ").Append(waitedMinutes).Append(" phút (đã thanh toán, chưa nhận đơn).");
        return sb.ToString();
    }

    private static string FormatVnd(long amount) =>
        string.Format(CultureInfo.GetCultureInfo("vi-VN"), "{0:N0} đ", amount);
}
