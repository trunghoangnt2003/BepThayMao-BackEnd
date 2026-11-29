using System.Text.RegularExpressions;
using Bepthaymao.Domain.Common;

namespace Bepthaymao.Domain.Branches;

public sealed partial class Branch
{
    private Branch() { }

    public Guid Id { get; private set; }
    public Guid OwnerId { get; private set; }
    public double Lat { get; private set; }
    public double Lng { get; private set; }
    public int AbandonedThresholdMinutes { get; private set; }
    public long? TelegramChatId { get; private set; }
    public string? TelegramChatTitle { get; private set; }
    public TelegramConnectionStatus? TelegramStatus { get; private set; }
    public string? TelegramLastError { get; private set; }
    public string? BankAccountNo { get; private set; }
    public string? BankCode { get; private set; }
    public string? SepayAccountRef { get; private set; }
    public QrProvider QrProvider { get; private set; }
    public string Name { get; private set; } = "";
    public string Address { get; private set; } = "";
    public string Phone { get; private set; } = "";
    public TimeOnly OpenTime { get; private set; }
    public TimeOnly CloseTime { get; private set; }
    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static Branch Create(Guid id, Guid ownerId, BranchDetails details, DateTimeOffset createdAt)
    {
        if (id == Guid.Empty) throw new DomainRuleException("id", "Mã cơ sở không hợp lệ.");
        if (ownerId == Guid.Empty) throw new DomainRuleException("ownerId", "Mã chủ sở hữu không hợp lệ.");
        Branch branch = new() { Id = id, OwnerId = ownerId, CreatedAt = createdAt.ToUniversalTime() };
        branch.ApplyOwnerDetails(details);
        return branch;
    }

    public bool ApplyOwnerDetails(BranchDetails details)
    {
        (string name, string address, string phone, double lat, double lng, TimeOnly openTime, TimeOnly closeTime,
            int abandonedThresholdMinutes, long? telegramChatId, string? bankAccountNo,
            string? bankCode, string? sepayAccountRef, bool isActive, QrProvider qrProvider) = details;
        if (!Enum.IsDefined(qrProvider)) throw new DomainRuleException("qrProvider", "Chọn VietQR hoặc SePay.");
        name = name.Trim();
        address = address.Trim();
        if (name.Length is 0 or > 200) throw new DomainRuleException("name", "Nhập tên cơ sở (tối đa 200 ký tự).");
        if (address.Length is 0 or > 500) throw new DomainRuleException("address", "Nhập địa chỉ (tối đa 500 ký tự).");
        phone = NormalizePhone(phone);
        EnsureOpensBeforeCloses(openTime, closeTime);
        if (!double.IsFinite(lat) || lat is < -90 or > 90) throw new DomainRuleException("lat", "Vĩ độ nằm trong khoảng từ -90 đến 90.");
        if (!double.IsFinite(lng) || lng is < -180 or > 180) throw new DomainRuleException("lng", "Kinh độ nằm trong khoảng từ -180 đến 180.");
        EnsureThreshold(abandonedThresholdMinutes);
        if (telegramChatId == 0) throw new DomainRuleException("telegramChatId", "chat_id Telegram phải là số nguyên khác 0 (group có giá trị âm).");
        bankAccountNo = NormalizeOptional(bankAccountNo, 50, "bankAccountNo");
        bankCode = NormalizeOptional(bankCode, 20, "bankCode");
        sepayAccountRef = NormalizeOptional(sepayAccountRef, 100, "sepayAccountRef");
        bool changed = Name != name || Address != address || Phone != phone || OpenTime != openTime || CloseTime != closeTime || IsActive != isActive ||
            Lat != lat || Lng != lng || AbandonedThresholdMinutes != abandonedThresholdMinutes ||
            TelegramChatId != telegramChatId || BankAccountNo != bankAccountNo || BankCode != bankCode || SepayAccountRef != sepayAccountRef || QrProvider != qrProvider;
        QrProvider = qrProvider;
        (Name, Address, Phone, OpenTime, CloseTime, IsActive) = (name, address, phone, openTime, closeTime, isActive);
        (Lat, Lng, AbandonedThresholdMinutes, TelegramChatId, BankAccountNo, BankCode, SepayAccountRef) =
            (lat, lng, abandonedThresholdMinutes, telegramChatId, bankAccountNo, bankCode, sepayAccountRef);
        return changed;
    }

    /// <summary>Liên kết group Telegram (luồng liên kết của Owner); xóa lỗi cũ.</summary>
    public void LinkTelegram(long chatId, string? title)
    {
        if (chatId == 0) throw new DomainRuleException("telegramChatId", "chat_id Telegram phải khác 0.");
        string? trimmed = title?.Trim();
        TelegramChatId = chatId;
        TelegramChatTitle = string.IsNullOrEmpty(trimmed) ? null : trimmed[..Math.Min(trimmed.Length, 255)];
        TelegramStatus = TelegramConnectionStatus.Connected;
        TelegramLastError = null;
    }

    public void UnlinkTelegram()
    {
        TelegramChatId = null;
        TelegramChatTitle = null;
        TelegramStatus = null;
        TelegramLastError = null;
    }

    /// <summary>Đánh dấu lỗi kết nối khi cơ sở đang có group. <paramref name="error"/> phải là mô tả đã làm sạch.</summary>
    public void MarkTelegramError(string error)
    {
        if (TelegramChatId is null) return;
        TelegramStatus = TelegramConnectionStatus.Error;
        TelegramLastError = error.Length > 300 ? error[..300] : error;
    }

    public void MarkTelegramConnected()
    {
        if (TelegramChatId is null) return;
        TelegramStatus = TelegramConnectionStatus.Connected;
        TelegramLastError = null;
    }

    /// <summary>Group nâng cấp lên supergroup: chat_id mới thay chat_id cũ.</summary>
    public void MigrateTelegramChat(long newChatId)
    {
        if (newChatId == 0) throw new DomainRuleException("telegramChatId", "chat_id Telegram phải khác 0.");
        TelegramChatId = newChatId;
    }

    /// <summary>Quản lý chỉ sửa bốn trường này; danh tính, vị trí, trạng thái, kênh Telegram và tài khoản nhận tiền chỉ Chủ sở hữu sửa.</summary>
    public bool ApplyManagerSettings(string phone, TimeOnly openTime, TimeOnly closeTime, int abandonedThresholdMinutes)
    {
        phone = NormalizePhone(phone);
        EnsureOpensBeforeCloses(openTime, closeTime);
        EnsureThreshold(abandonedThresholdMinutes);
        bool changed = Phone != phone || OpenTime != openTime || CloseTime != closeTime ||
            AbandonedThresholdMinutes != abandonedThresholdMinutes;
        (Phone, OpenTime, CloseTime, AbandonedThresholdMinutes) =
            (phone, openTime, closeTime, abandonedThresholdMinutes);
        return changed;
    }

    private static string NormalizePhone(string phone)
    {
        phone = string.Concat(phone.Where(character => !char.IsWhiteSpace(character) && character != '.'));
        if (!PhonePattern().IsMatch(phone)) throw new DomainRuleException("phone", "Nhập số điện thoại hợp lệ, ví dụ 0901 234 567.");
        return phone;
    }

    private static void EnsureOpensBeforeCloses(TimeOnly openTime, TimeOnly closeTime)
    {
        if (openTime >= closeTime) throw new DomainRuleException("openTime", "Giờ đóng phải sau giờ mở trong cùng một ngày.");
    }

    private static void EnsureThreshold(int abandonedThresholdMinutes)
    {
        if (abandonedThresholdMinutes is < 1 or > 1440) throw new DomainRuleException("abandonedThresholdMinutes", "Nhập số phút là số nguyên, tối thiểu 1.");
    }

    private static string? NormalizeOptional(string? value, int maxLength, string field)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length > maxLength) throw new DomainRuleException(field, $"Nhập tối đa {maxLength} ký tự.");
        return value;
    }

    [GeneratedRegex(@"^(\+84|0)[0-9]{8,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex PhonePattern();
}
