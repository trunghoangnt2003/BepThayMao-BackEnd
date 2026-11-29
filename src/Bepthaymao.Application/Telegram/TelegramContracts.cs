namespace Bepthaymao.Application.Telegram;

/// <summary>Nhận update từ webhook Telegram: ghi bền vững rồi để Worker xử lý. Người gọi đã kiểm secret.</summary>
public interface ITelegramWebhookIngest
{
    /// <summary>Trả <c>true</c> khi update mới được ghi; <c>false</c> khi trùng <c>update_id</c> hoặc loại không hỗ trợ.</summary>
    Task<bool> ReceiveAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken);
}

public sealed record TelegramConnectionDto(Guid BranchId, string BranchName, long? ChatId, string? ChatTitle, string? Status, string? LastError);

public sealed record DiscoveredChatDto(long ChatId, string Title, DateTimeOffset DiscoveredAt);

public sealed record LinkBranchTelegramRequest(long ChatId);

public sealed record TelegramLinkCodeDto(string Code, DateTimeOffset ExpiresAt, string? DeepLink);

public sealed record TelegramLinkStatusDto(bool Linked, string? TelegramUsername, DateTimeOffset? LinkedAt);

public sealed record TelegramLinkedUserDto(Guid UserId, string UserName, string Role, Guid? BranchId, string? BranchName,
    string? TelegramUsername, DateTimeOffset LinkedAt);

/// <summary>Quản trị liên kết Telegram: group của cơ sở (Owner) và tài khoản nhân viên (Owner, Manager).</summary>
public interface ITelegramAdmin
{
    Task<IReadOnlyList<TelegramConnectionDto>> ListConnectionsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<DiscoveredChatDto>> ListDiscoveredChatsAsync(CancellationToken cancellationToken);
    Task<TelegramConnectionDto> LinkBranchAsync(Guid branchId, long chatId, CancellationToken cancellationToken);
    Task UnlinkBranchAsync(Guid branchId, CancellationToken cancellationToken);
    /// <summary>Ghi yêu cầu gửi tin thử vào outbox; Worker gửi và cập nhật trạng thái kết nối.</summary>
    Task RequestTestMessageAsync(Guid branchId, CancellationToken cancellationToken);
    Task<TelegramLinkCodeDto> CreateLinkCodeAsync(CancellationToken cancellationToken);
    Task<TelegramLinkStatusDto> GetMyLinkAsync(CancellationToken cancellationToken);
    Task UnlinkMineAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<TelegramLinkedUserDto>> ListLinkedUsersAsync(CancellationToken cancellationToken);
    Task UnlinkUserAsync(Guid userId, CancellationToken cancellationToken);
}
