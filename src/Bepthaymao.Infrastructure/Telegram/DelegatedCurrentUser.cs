using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Auth;

namespace Bepthaymao.Infrastructure.Telegram;

/// <summary>
/// Danh tính do Worker dựng cho từng callback Telegram từ tài khoản đã liên kết, để lệnh đổi trạng thái đơn
/// kiểm quyền như khi gọi qua Web. Mặc định không có danh tính; chỉ <see cref="TelegramUpdateConsumer"/> đặt giá trị.
/// </summary>
public sealed class DelegatedCurrentUser : ICurrentUser
{
    public Guid? UserId { get; private set; }
    public UserRole? Role { get; private set; }
    public Guid? OwnerId { get; private set; }
    public Guid? BranchId { get; private set; }
    public bool IsSet => UserId is not null;

    public void Set(AuthenticatedUser user)
    {
        UserId = user.Id;
        Role = user.Role;
        OwnerId = user.OwnerId;
        BranchId = user.BranchId;
    }

    public void Clear() => (UserId, Role, OwnerId, BranchId) = (null, null, null, null);
}
