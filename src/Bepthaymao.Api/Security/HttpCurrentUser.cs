using System.Security.Claims;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Auth;

namespace Bepthaymao.Api.Security;

internal sealed class HttpCurrentUser(IHttpContextAccessor accessor, SystemScopeGrant systemGrant, Bepthaymao.Infrastructure.Telegram.DelegatedCurrentUser delegated) : ICurrentUser, IDataScope
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    // Fail-closed: chỉ scope ngoài yêu cầu HTTP được cấp tường minh (CreateSystemScope) mới là phạm vi hệ thống.
    // Thiếu HttpContext mà không được cấp thì không thấy dữ liệu cơ sở nào; yêu cầu HTTP luôn theo claim đã kiểm chữ ký.
    public bool IsSystem => accessor.HttpContext is null && systemGrant.Granted;

    // DelegatedCurrentUser chỉ được đặt bởi consumer Telegram ngoài yêu cầu HTTP; yêu cầu HTTP thật luôn theo claim.
    private bool UseDelegated => delegated.IsSet && accessor.HttpContext is null;

    public Guid? UserId => UseDelegated ? delegated.UserId : ReadGuid("sub");
    public Guid? OwnerId => UseDelegated ? delegated.OwnerId : ReadGuid("owner_id") ?? RequestStaffAccess.Read(accessor.HttpContext)?.Access.OwnerId;
    Guid? IDataScope.OwnerId => UseDelegated ? delegated.OwnerId : ReadGuid("owner_id");
    public Guid? BranchId => UseDelegated ? delegated.BranchId : RequestStaffAccess.Read(accessor.HttpContext)?.SelectedBranchId ?? ReadGuid("branch_id");
    public UserRole? Role => UseDelegated ? delegated.Role : Enum.TryParse(Principal?.FindFirstValue("role"), out UserRole role) ? role : null;

    private Guid? ReadGuid(string claim) => Guid.TryParse(Principal?.FindFirstValue(claim), out Guid value) ? value : null;
}
