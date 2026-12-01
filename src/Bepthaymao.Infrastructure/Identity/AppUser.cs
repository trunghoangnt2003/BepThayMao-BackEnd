using Microsoft.AspNetCore.Identity;

namespace Bepthaymao.Infrastructure.Identity;

public sealed class AppUser : IdentityUser<Guid>
{
    public Guid? StaffOwnerId { get; set; }
    public Guid? StaffRoleId { get; set; }
    public string DisplayName { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public bool IsPrimaryManager { get; set; }
    public long AccessVersion { get; set; } = 1;
    public Guid? OwnerId { get; set; }
    public Guid? BranchId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Xóa mềm: tài khoản ẩn khỏi danh sách, không đăng nhập được; lịch sử thao tác vẫn trỏ được.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}
