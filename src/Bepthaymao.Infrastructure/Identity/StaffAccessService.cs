using Bepthaymao.Application.Auth;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Bepthaymao.Infrastructure.Identity;

internal sealed class StaffAccessService(AppDbContext db, UserManager<AppUser> users) : IStaffAccessService
{
    public async Task<StaffAccessDto?> ResolveAsync(Guid userId, CancellationToken cancellationToken)
    {
        AppUser? user = await db.Users.AsNoTracking().SingleOrDefaultAsync(value => value.Id == userId, cancellationToken);
        if (user is null || !user.IsActive) return null;
        IList<string> roles = await users.GetRolesAsync(user);
        if (roles.Count != 1) return null;
        bool admin = roles[0] == nameof(UserRole.Owner);
        if (!admin && roles[0] is not (nameof(UserRole.BranchManager) or nameof(UserRole.BranchStaff))) return null;
        Guid? ownerId = admin ? user.OwnerId : user.StaffOwnerId ?? await db.Branches.IgnoreQueryFilters().Where(branch => branch.Id == user.BranchId)
            .Select(branch => (Guid?)branch.OwnerId).SingleOrDefaultAsync(cancellationToken);
        if (ownerId is null) return null;
        var role = user.StaffRoleId is { } roleId
            ? await db.StaffRoles.AsNoTracking().SingleOrDefaultAsync(value => value.Id == roleId && value.OwnerId == ownerId, cancellationToken)
            : await db.StaffRoles.AsNoTracking().SingleOrDefaultAsync(value => value.OwnerId == ownerId && value.DefaultKind == (roles[0] == nameof(UserRole.BranchManager) ? "manager" : "employee"), cancellationToken);
        if (!admin && user.StaffRoleId is not null && role is null) return null;
        List<Guid> assigned = await db.StaffBranchAssignments.Where(value => value.UserId == userId).Select(value => value.BranchId).ToListAsync(cancellationToken);
        if (!admin && assigned.Count == 0 && user.StaffRoleId is null && roles[0] == nameof(UserRole.BranchManager) && user.BranchId is { } legacyBranch) assigned.Add(legacyBranch);
        List<AccessBranchDto> branches = await db.Branches.IgnoreQueryFilters().AsNoTracking()
            .Where(branch => branch.OwnerId == ownerId && (admin || assigned.Contains(branch.Id)))
            .OrderBy(branch => branch.Name).ThenBy(branch => branch.Id).Select(branch => new AccessBranchDto(branch.Id, branch.Name))
            .ToListAsync(cancellationToken);
        return new(ownerId.Value, admin ? Guid.Empty : role?.Id ?? Guid.Empty, admin ? "Admin" : role?.Name ?? "Quản lý", admin,
            admin ? PermissionCatalog.All : role?.Permissions ?? PermissionCatalog.Defaults(roles[0] == nameof(UserRole.BranchManager)),
            branches, admin ? null : branches.Any(branch => branch.Id == user.BranchId) ? user.BranchId : branches.FirstOrDefault()?.Id, user.AccessVersion);
    }

    public async Task<IReadOnlyList<Guid>> RecipientsAsync(Guid branchId, CancellationToken cancellationToken)
    {
        Guid? ownerId = await db.Branches.IgnoreQueryFilters().Where(branch => branch.Id == branchId)
            .Select(branch => (Guid?)branch.OwnerId).SingleOrDefaultAsync(cancellationToken);
        if (ownerId is null) return [];
        List<Guid> candidates = await db.Users.AsNoTracking().Where(user => user.IsActive &&
            (user.OwnerId == ownerId || user.StaffOwnerId == ownerId || user.BranchId == branchId))
            .Select(user => user.Id).ToListAsync(cancellationToken);
        List<Guid> allowed = [];
        foreach (Guid id in candidates)
        {
            StaffAccessDto? access = await ResolveAsync(id, cancellationToken);
            if (access is not null && access.Permissions.Contains("orders.read", StringComparer.Ordinal) && access.Branches.Any(branch => branch.Id == branchId))
                allowed.Add(id);
        }
        return allowed;
    }
}
