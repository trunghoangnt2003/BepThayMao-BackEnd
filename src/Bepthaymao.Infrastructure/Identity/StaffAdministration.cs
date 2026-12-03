using System.Text.Json;
using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Auth;
using Bepthaymao.Application.Abstractions.Persistence;
using Bepthaymao.Domain.Staff;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bepthaymao.Infrastructure.Identity;

internal sealed class StaffAdministration(AppDbContext db, UserManager<AppUser> users, IStaffAccessService access,
    IRefreshTokenService refreshTokens, TimeProvider clock) : IStaffAdministration
{
    private static readonly JsonSerializerOptions _json = JsonSerializerOptions.Web;

    public async Task<IReadOnlyList<StaffRoleDto>> RolesAsync(Guid actorId, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await AuthorizeAsync(actorId, ["roles.manage", "accounts.read"], cancellationToken);
        await TenantAccessBootstrap.RolesAsync(db, actor.OwnerId, cancellationToken);
        List<StaffRole> roles = await db.StaffRoles.AsNoTracking().Where(role => role.OwnerId == actor.OwnerId).OrderBy(role => role.Name).ToListAsync(cancellationToken);
        List<AppUser> accounts = await OwnedAccountsAsync(actor.OwnerId, cancellationToken);
        return [new(Guid.Empty, "Admin", PermissionCatalog.All, true, accounts.Count(user => user.OwnerId == actor.OwnerId)),
            .. roles.Select(role => new StaffRoleDto(role.Id, role.Name, role.Permissions, false,
                accounts.Count(user => user.StaffRoleId == role.Id || (user.StaffRoleId == null && user.BranchId != null && role.DefaultKind == "manager"))))];
    }

    public async Task<StaffRoleDto> SaveRoleAsync(Guid actorId, Guid? roleId, RoleInput input, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await AuthorizeAsync(actorId, ["roles.manage"], cancellationToken);
        await TenantAccessBootstrap.RolesAsync(db, actor.OwnerId, cancellationToken);
        PermissionCatalog.Validate(input.Permissions);
        EnsureGrant(actor, input.Permissions);
        if (roleId == Guid.Empty) throw new ForbiddenException();
        StaffRole? role = roleId is { } id
            ? await db.StaffRoles.SingleOrDefaultAsync(value => value.Id == id && value.OwnerId == actor.OwnerId, cancellationToken) ?? throw new NotFoundException()
            : null;
        if (!actor.IsAdmin && role is not null)
        {
            List<StaffAccountDto> affected = [.. (await AccountsAsync(actorId, cancellationToken)).Where(account => account.RoleId == role.Id)];
            int count = await db.Users.CountAsync(user => user.StaffRoleId == role.Id && user.DeletedAt == null, cancellationToken);
            if (count != affected.Count) throw new ForbiddenException();
        }
        object before = role is null ? new { } : new { role.Name, role.Permissions };
        await ((IUnitOfWork)db).ExecuteInTransactionAsync(async token =>
        {
            if (role is null) { role = StaffRole.Create(actor.OwnerId, input.Name, input.Permissions); db.StaffRoles.Add(role); }
            else role.Update(input.Name, input.Permissions);
            Audit(actor, actorId, role.Id, "role.save", before, new { role.Name, role.Permissions });
            await SaveAsync(token);
            await db.Users.Where(user => user.StaffRoleId == role.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(user => user.AccessVersion, user => user.AccessVersion + 1), token);
            // Permissions are also resolved from the current role on every request and before realtime/Telegram delivery.
        }, cancellationToken);
        return new(role!.Id, role.Name, role.Permissions, false, await db.Users.CountAsync(user => user.StaffRoleId == role.Id && user.DeletedAt == null, cancellationToken));
    }

    public async Task<IReadOnlyList<StaffAccountDto>> AccountsAsync(Guid actorId, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await AuthorizeAsync(actorId, ["accounts.read"], cancellationToken);
        await TenantAccessBootstrap.RolesAsync(db, actor.OwnerId, cancellationToken);
        List<AppUser> accounts = await OwnedAccountsAsync(actor.OwnerId, cancellationToken);
        List<StaffRole> roles = await db.StaffRoles.AsNoTracking().Where(role => role.OwnerId == actor.OwnerId).ToListAsync(cancellationToken);
        List<StaffAccountDto> result = [];
        foreach (AppUser user in accounts)
        {
            bool admin = user.OwnerId == actor.OwnerId;
            if (admin && !actor.IsAdmin) continue;
            Guid[] assigned = await AssignedAsync(user, cancellationToken);
            if (!actor.IsAdmin && assigned.Any(id => actor.Branches.All(branch => branch.Id != id))) continue;
            StaffRole? role = roles.Find(value => value.Id == user.StaffRoleId) ?? roles.Find(value => value.DefaultKind == "manager");
            result.Add(new(user.Id, user.UserName!, string.IsNullOrWhiteSpace(user.DisplayName) ? user.UserName! : user.DisplayName,
                admin ? Guid.Empty : role!.Id, admin ? "Admin" : role!.Name,
                [.. actor.Branches.Where(branch => admin || assigned.Contains(branch.Id))], user.IsActive, admin));
        }
        return result;
    }

    public async Task<StaffAccountDto> CreateAsync(Guid actorId, CreateStaffInput input, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await AuthorizeAsync(actorId, ["accounts.manage"], cancellationToken);
        ValidateAccount(input.DisplayName, input.BranchIds);
        if (input.Identifier.Length is < 3 or > 64 || input.Identifier.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '@' or '+' or '-')))
            throw Invalid("identifier", "Tên đăng nhập từ 3 đến 64 ký tự không dấu, không khoảng trắng.");
        ValidatePassword(input.Password);
        StaffRole role = await RoleAsync(actor, input.RoleId, cancellationToken);
        EnsureBranches(actor, input.BranchIds);
        AppUser user = new()
        {
            Id = Guid.CreateVersion7(),
            UserName = input.Identifier,
            DisplayName = input.DisplayName.Trim(),
            StaffOwnerId = actor.OwnerId,
            StaffRoleId = role.Id,
            BranchId = input.BranchIds[0],
            CreatedAt = clock.GetUtcNow(),
        };
        await ((IUnitOfWork)db).ExecuteInTransactionAsync(async token =>
        {
            Check(await users.CreateAsync(user, input.Password));
            Check(await users.AddToRoleAsync(user, role.DefaultKind == "manager" ? nameof(UserRole.BranchManager) : nameof(UserRole.BranchStaff)));
            foreach (Guid branchId in input.BranchIds.Distinct()) db.StaffBranchAssignments.Add(new() { UserId = user.Id, BranchId = branchId });
            Audit(actor, actorId, user.Id, "account.create", new { }, new { user.UserName, user.DisplayName, user.StaffRoleId, input.BranchIds });
            await SaveAsync(token);
        }, cancellationToken);
        return new(user.Id, user.UserName!, user.DisplayName, role.Id, role.Name,
            [.. actor.Branches.Where(branch => input.BranchIds.Contains(branch.Id))], true, false);
    }

    public async Task<StaffAccountDto> UpdateAsync(Guid actorId, Guid userId, UpdateStaffInput input, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await AuthorizeAsync(actorId, ["accounts.manage"], cancellationToken);
        ValidateAccount(input.DisplayName, input.BranchIds);
        EnsureBranches(actor, input.BranchIds);
        AppUser user = await TargetAsync(actor, userId, cancellationToken);
        StaffRole role = await RoleAsync(actor, input.RoleId, cancellationToken);
        Guid[] previous = await AssignedAsync(user, cancellationToken);
        object before = new { user.DisplayName, user.StaffRoleId, user.IsActive, BranchIds = previous };
        await ((IUnitOfWork)db).ExecuteInTransactionAsync(async token =>
        {
            user.DisplayName = input.DisplayName.Trim();
            user.StaffRoleId = role.Id;
            user.StaffOwnerId = actor.OwnerId;
            if (user.BranchId is not { } old || !input.BranchIds.Contains(old)) { user.BranchId = input.BranchIds[0]; user.IsPrimaryManager = false; }
            user.IsActive = input.IsActive;
            user.AccessVersion++;
            Check(await users.UpdateAsync(user));
            IList<string> existing = await users.GetRolesAsync(user);
            string persona = role.DefaultKind == "manager" ? nameof(UserRole.BranchManager) : nameof(UserRole.BranchStaff);
            if (!existing.Contains(persona, StringComparer.Ordinal))
            {
                Check(await users.RemoveFromRolesAsync(user, existing));
                Check(await users.AddToRoleAsync(user, persona));
            }
            await db.StaffBranchAssignments.Where(value => value.UserId == user.Id).ExecuteDeleteAsync(token);
            foreach (Guid branchId in input.BranchIds.Distinct()) db.StaffBranchAssignments.Add(new() { UserId = user.Id, BranchId = branchId });
            Audit(actor, actorId, user.Id, "account.assign", before, new { user.DisplayName, user.StaffRoleId, user.IsActive, input.BranchIds });
            await refreshTokens.RevokeAllForUserAsync(user.Id, token);
            await SaveAsync(token);
        }, cancellationToken);
        return new(user.Id, user.UserName!, user.DisplayName, role.Id, role.Name,
            [.. actor.Branches.Where(branch => input.BranchIds.Contains(branch.Id))], user.IsActive, false);
    }

    public async Task DeleteRoleAsync(Guid actorId, Guid roleId, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await AuthorizeAsync(actorId, ["roles.manage"], cancellationToken);
        if (roleId == Guid.Empty) throw new ForbiddenException();
        StaffRole role = await db.StaffRoles.SingleOrDefaultAsync(value => value.Id == roleId && value.OwnerId == actor.OwnerId, cancellationToken)
            ?? throw new NotFoundException();
        List<AppUser> accounts = await OwnedAccountsAsync(actor.OwnerId, cancellationToken);
        // Quản lý cũ chưa gán vai trò được tính là vai trò mặc định "manager".
        int assigned = accounts.Count(user => user.OwnerId == null
            && (user.StaffRoleId == role.Id || (user.StaffRoleId == null && user.BranchId != null && role.DefaultKind == "manager")));
        if (assigned > 0)
            throw new ConflictException("role", $"Vai trò đang gán cho {assigned} tài khoản. Đổi vai trò của các tài khoản đó trước khi xóa.");
        await ((IUnitOfWork)db).ExecuteInTransactionAsync(async token =>
        {
            role.Delete(clock.GetUtcNow());
            Audit(actor, actorId, role.Id, "role.delete", new { role.Name, role.Permissions }, new { Deleted = true });
            await SaveAsync(token);
        }, cancellationToken);
    }

    public async Task DeleteAccountAsync(Guid actorId, Guid userId, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await AuthorizeAsync(actorId, ["accounts.manage"], cancellationToken);
        if (userId == actorId) throw Invalid("account", "Không thể tự xóa tài khoản đang đăng nhập.");
        AppUser user = await TargetAsync(actor, userId, cancellationToken);
        object before = new { user.UserName, user.DisplayName, user.StaffRoleId, user.IsActive };
        await ((IUnitOfWork)db).ExecuteInTransactionAsync(async token =>
        {
            user.DeletedAt = clock.GetUtcNow();
            user.IsActive = false;
            user.IsPrimaryManager = false;
            // Giải phóng tên đăng nhập để tạo lại được; tên hiển thị giữ nguyên cho lịch sử.
            user.UserName = $"deleted.{user.Id:N}";
            user.AccessVersion++;
            Check(await users.UpdateAsync(user));
            await db.StaffBranchAssignments.Where(value => value.UserId == user.Id).ExecuteDeleteAsync(token);
            await refreshTokens.RevokeAllForUserAsync(user.Id, token);
            Audit(actor, actorId, user.Id, "account.delete", before, new { Deleted = true, SessionsRevoked = true });
            await SaveAsync(token);
        }, cancellationToken);
    }

    public async Task ResetPasswordAsync(Guid actorId, Guid userId, string password, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await AuthorizeAsync(actorId, ["accounts.manage"], cancellationToken);
        ValidatePassword(password);
        AppUser user = await TargetAsync(actor, userId, cancellationToken);
        await ((IUnitOfWork)db).ExecuteInTransactionAsync(async token =>
        {
            Check(await users.RemovePasswordAsync(user));
            Check(await users.AddPasswordAsync(user, password));
            user.AccessVersion++;
            Check(await users.UpdateAsync(user));
            await refreshTokens.RevokeAllForUserAsync(user.Id, token);
            Audit(actor, actorId, user.Id, "account.password-reset", new { }, new { SessionsRevoked = true });
            await SaveAsync(token);
        }, cancellationToken);
    }

    private async Task<StaffAccessDto> AuthorizeAsync(Guid userId, string[] anyPermissions, CancellationToken token)
    {
        StaffAccessDto actor = await access.ResolveAsync(userId, token) ?? throw new ForbiddenException();
        return anyPermissions.Any(permission => actor.Permissions.Contains(permission, StringComparer.Ordinal)) ? actor : throw new ForbiddenException();
    }

    private async Task<StaffRole> RoleAsync(StaffAccessDto actor, Guid roleId, CancellationToken token)
    {
        if (roleId == Guid.Empty) throw new ForbiddenException();
        StaffRole role = await db.StaffRoles.FirstOrDefaultAsync(value => value.Id == roleId && value.OwnerId == actor.OwnerId, token) ?? throw new NotFoundException();
        EnsureGrant(actor, role.Permissions);
        return role;
    }

    private async Task<AppUser> TargetAsync(StaffAccessDto actor, Guid userId, CancellationToken token)
    {
        AppUser user = (await OwnedAccountsAsync(actor.OwnerId, token)).Find(value => value.Id == userId) ?? throw new NotFoundException();
        if (user.OwnerId is not null) throw new ForbiddenException();
        EnsureBranches(actor, await AssignedAsync(user, token));
        return user;
    }

    private async Task<List<AppUser>> OwnedAccountsAsync(Guid ownerId, CancellationToken token)
    {
        List<Guid> branches = await db.Branches.IgnoreQueryFilters().Where(branch => branch.OwnerId == ownerId).Select(branch => branch.Id).ToListAsync(token);
        return await db.Users.Where(user => user.DeletedAt == null
                && (user.OwnerId == ownerId || user.StaffOwnerId == ownerId || (user.BranchId != null && branches.Contains(user.BranchId.Value))))
            .OrderBy(user => user.UserName).ToListAsync(token);
    }

    private async Task<Guid[]> AssignedAsync(AppUser user, CancellationToken token)
    {
        Guid[] ids = await db.StaffBranchAssignments.Where(value => value.UserId == user.Id).Select(value => value.BranchId).ToArrayAsync(token);
        return ids.Length == 0 && user.StaffRoleId == null && user.BranchId is { } legacy ? [legacy] : ids;
    }

    private static void EnsureGrant(StaffAccessDto actor, IReadOnlyList<string> requested)
    {
        if (requested.Except(actor.Permissions, StringComparer.Ordinal).Any()) throw new ForbiddenException();
    }

    private static void EnsureBranches(StaffAccessDto actor, IReadOnlyList<Guid> branches)
    {
        if (branches.Any(id => actor.Branches.All(branch => branch.Id != id))) throw new NotFoundException();
    }

    private static void ValidateAccount(string name, IReadOnlyList<Guid> branches)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120 || name.Any(char.IsControl)) throw Invalid("displayName", "Nhập tên nhân viên, tối đa 120 ký tự.");
        if (branches.Count is 0 or > 100 || branches.Any(id => id == Guid.Empty)) throw Invalid("branchIds", "Chọn từ một đến 100 cơ sở hợp lệ.");
    }

    public async Task ChangeOwnPasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        StaffAccessDto actor = await access.ResolveAsync(userId, cancellationToken) ?? throw new ForbiddenException();
        if (newPassword.Length is < 10 or > 128) throw Invalid("newPassword", "Mật khẩu mới phải từ 10 đến 128 ký tự.");
        if (string.Equals(newPassword, currentPassword, StringComparison.Ordinal)) throw Invalid("newPassword", "Mật khẩu mới phải khác mật khẩu hiện tại.");
        AppUser user = await users.FindByIdAsync(userId.ToString()) ?? throw new ForbiddenException();
        await ((IUnitOfWork)db).ExecuteInTransactionAsync(async token =>
        {
            IdentityResult changed = await users.ChangePasswordAsync(user, currentPassword, newPassword);
            if (changed.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.PasswordMismatch)))
                throw Invalid("currentPassword", "Mật khẩu hiện tại không đúng.");
            Check(changed);
            user.AccessVersion++;
            Check(await users.UpdateAsync(user));
            await refreshTokens.RevokeAllForUserAsync(user.Id, token);
            Audit(actor, userId, user.Id, "account.password-change", new { }, new { SessionsRevoked = true });
            await SaveAsync(token);
        }, cancellationToken);
    }

    private static void ValidatePassword(string password)
    {
        if (password.Length is < 10 or > 128) throw Invalid("password", "Mật khẩu phải từ 10 đến 128 ký tự.");
    }

    private static ValidationException Invalid(string field, string message) => new(new Dictionary<string, string[]> { [field] = [message] });

    private static void Check(IdentityResult result)
    {
        if (result.Succeeded) return;
        if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.DuplicateUserName))) throw new ConflictException("identifier", "Tên đăng nhập đã được sử dụng.");
        throw Invalid("account", "Không lưu được tài khoản. Kiểm tra tên đăng nhập và mật khẩu.");
    }

    private void Audit(StaffAccessDto actor, Guid actorId, Guid targetId, string action, object before, object after) => db.StaffAccessAudits.Add(new()
    {
        Id = Guid.CreateVersion7(),
        OwnerId = actor.OwnerId,
        ActorUserId = actorId,
        TargetId = targetId,
        Action = action,
        Before = JsonSerializer.Serialize(before, _json),
        After = JsonSerializer.Serialize(after, _json),
        CreatedAt = clock.GetUtcNow(),
    });

    private async Task SaveAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { throw new ConflictException("name", "Tên vai trò hoặc tài khoản đã tồn tại."); }
    }
}
