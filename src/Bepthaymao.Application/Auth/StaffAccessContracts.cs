using System.Text.Json.Serialization;
using Bepthaymao.Application.Abstractions.Errors;

namespace Bepthaymao.Application.Auth;

public sealed record PermissionDefinition(string Key, string Label, string Group, bool Sensitive = false);
public sealed record AccessBranchDto(Guid Id, string Name);
public sealed record StaffAccessDto([property: JsonIgnore] Guid OwnerId, Guid RoleId, string RoleName, bool IsAdmin, IReadOnlyList<string> Permissions,
    IReadOnlyList<AccessBranchDto> Branches, Guid? SelectedBranchId, long Version);
public sealed record StaffRoleDto(Guid Id, string Name, IReadOnlyList<string> Permissions, bool IsProtected, int AssignedAccounts);
public sealed record RoleInput(string Name, IReadOnlyList<string> Permissions);
public sealed record StaffAccountDto(Guid Id, string Identifier, string DisplayName, Guid RoleId, string RoleName,
    IReadOnlyList<AccessBranchDto> Branches, bool IsActive, bool IsAdmin);
public sealed record CreateStaffInput(string Identifier, string DisplayName, string Password, Guid RoleId, IReadOnlyList<Guid> BranchIds);
public sealed record UpdateStaffInput(string DisplayName, Guid RoleId, IReadOnlyList<Guid> BranchIds, bool IsActive);

public interface IStaffAccessService
{
    Task<StaffAccessDto?> ResolveAsync(Guid userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> RecipientsAsync(Guid branchId, CancellationToken cancellationToken);
}

public interface IStaffAdministration
{
    Task<IReadOnlyList<StaffRoleDto>> RolesAsync(Guid actorId, CancellationToken cancellationToken);
    Task<StaffRoleDto> SaveRoleAsync(Guid actorId, Guid? roleId, RoleInput input, CancellationToken cancellationToken);
    Task<IReadOnlyList<StaffAccountDto>> AccountsAsync(Guid actorId, CancellationToken cancellationToken);
    Task<StaffAccountDto> CreateAsync(Guid actorId, CreateStaffInput input, CancellationToken cancellationToken);
    Task<StaffAccountDto> UpdateAsync(Guid actorId, Guid userId, UpdateStaffInput input, CancellationToken cancellationToken);
    /// <summary>Xóa mềm vai trò; 409 khi còn tài khoản dùng, 403 với Admin.</summary>
    Task DeleteRoleAsync(Guid actorId, Guid roleId, CancellationToken cancellationToken);
    /// <summary>Xóa mềm tài khoản: khóa, thu hồi phiên, giải phóng tên đăng nhập; không xóa chủ chuỗi hay chính mình.</summary>
    Task DeleteAccountAsync(Guid actorId, Guid userId, CancellationToken cancellationToken);
    Task ResetPasswordAsync(Guid actorId, Guid userId, string password, CancellationToken cancellationToken);
    /// <summary>Tự đổi mật khẩu: kiểm mật khẩu hiện tại, thu hồi mọi phiên (kể cả phiên đang dùng).</summary>
    Task ChangeOwnPasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken cancellationToken);
}

public static class PermissionCatalog
{
    public static IReadOnlyList<PermissionDefinition> Definitions { get; } =
    [
        new("orders.read", "Xem đơn hàng", "Đơn hàng"),
        new("orders.process", "Nhận và cập nhật tiến độ", "Đơn hàng"),
        new("orders.cancel", "Huỷ đơn hàng", "Đơn hàng", true),
        new("payments.confirm", "Xác nhận thanh toán thủ công", "Đơn hàng", true),
        new("stock.read", "Xem tình trạng còn món", "Thực đơn"),
        new("stock.update", "Bật/tắt món ở cơ sở", "Thực đơn"),
        new("menu.manage", "Quản lý món và danh mục", "Thực đơn"),
        new("branches.read", "Xem thông tin cơ sở", "Cơ sở"),
        new("branches.update", "Sửa thông số vận hành", "Cơ sở"),
        new("branches.manage", "Quản trị cơ sở và tài khoản ngân hàng", "Cơ sở", true),
        new("reports.read", "Xem báo cáo doanh thu", "Báo cáo", true),
        new("telegram.self", "Liên kết Telegram cá nhân", "Liên kết"),
        new("telegram.manage", "Quản trị liên kết Telegram", "Liên kết", true),
        new("content.manage", "Quản lý giới thiệu và chính sách", "Nội dung"),
        new("accounts.read", "Xem tài khoản nhân viên", "Nhân sự"),
        new("accounts.manage", "Tạo, phân công, khoá và đặt lại mật khẩu", "Nhân sự", true),
        new("roles.manage", "Tạo vai trò và cấp quyền", "Nhân sự", true),
    ];

    public static string[] All => [.. Definitions.Select(value => value.Key)];
    public static string[] Defaults(bool manager) => manager
        ? ["orders.read", "orders.process", "orders.cancel", "stock.read", "stock.update", "branches.read", "branches.update", "reports.read", "telegram.self"]
        : ["orders.read", "orders.process", "stock.read", "stock.update", "telegram.self"];

    public static void Validate(IReadOnlyList<string> permissions)
    {
        if (permissions.Count > Definitions.Count || permissions.Any(permission => !All.Contains(permission, StringComparer.Ordinal)))
            throw new ValidationException(new Dictionary<string, string[]> { ["permissions"] = ["Danh sách quyền không hợp lệ."] });
        foreach (string resource in new[] { "orders", "stock", "branches", "accounts" })
        {
            if (permissions.Any(permission => permission.StartsWith(resource + ".", StringComparison.Ordinal) && permission != resource + ".read")
                && !permissions.Contains(resource + ".read", StringComparer.Ordinal))
                throw new ValidationException(new Dictionary<string, string[]> { ["permissions"] = [$"Cần quyền xem {resource} trước khi cấp quyền thay đổi."] });
        }
    }
}
