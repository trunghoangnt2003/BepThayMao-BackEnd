namespace Bepthaymao.Domain.Telegram;

/// <summary>Update Telegram đã nhận, khóa theo <c>update_id</c> để webhook idempotent. Không lưu payload thô (có PII).</summary>
public sealed class TelegramUpdate
{
    public long UpdateId { get; set; }
    public string Type { get; set; } = "";
    public DateTimeOffset ReceivedAt { get; set; }
}

/// <summary>Group bot đã được thêm vào, chờ Owner gán cho một cơ sở.</summary>
public sealed class TelegramDiscoveredChat
{
    public long ChatId { get; set; }
    public string Title { get; set; } = "";
    public string BotStatus { get; set; } = "";
    public DateTimeOffset DiscoveredAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Liên kết tài khoản nhân viên với Telegram User ID; định danh bảo mật là <see cref="TelegramUserId"/>, không phải username.</summary>
public sealed class TelegramUserLink
{
    public Guid UserId { get; set; }
    public long TelegramUserId { get; set; }
    public string? TelegramUsername { get; set; }
    public DateTimeOffset LinkedAt { get; set; }
}

/// <summary>Mã liên kết dùng một lần; chỉ lưu SHA-256 của mã.</summary>
public sealed class TelegramLinkCode
{
    public string CodeHash { get; set; } = "";
    public Guid UserId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>Tin Telegram của một đơn trong group cơ sở, để sửa tin khi đổi trạng thái.</summary>
public sealed class TelegramMessage
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public long ChatId { get; set; }
    public long MessageId { get; set; }
    public DateTimeOffset SentAt { get; set; }
    public DateTimeOffset? LastEditedAt { get; set; }
}
