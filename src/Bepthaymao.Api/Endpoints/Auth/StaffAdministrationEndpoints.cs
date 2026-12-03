using System.Text.Json.Serialization;
using Bepthaymao.Api.Endpoints.Menu;
using Bepthaymao.Api.Security;
using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Endpoints.Auth;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StaffRoleRequest([property: JsonRequired] string Name, [property: JsonRequired] IReadOnlyList<string> Permissions);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateStaffRequest([property: JsonRequired] string Identifier, [property: JsonRequired] string DisplayName,
    [property: JsonRequired] string Password, [property: JsonRequired] Guid RoleId, [property: JsonRequired] IReadOnlyList<Guid> BranchIds);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateStaffRequest([property: JsonRequired] string DisplayName, [property: JsonRequired] Guid RoleId,
    [property: JsonRequired] IReadOnlyList<Guid> BranchIds, [property: JsonRequired] bool IsActive);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResetStaffPasswordRequest([property: JsonRequired] string Password);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangeMyPasswordRequest([property: JsonRequired] string CurrentPassword, [property: JsonRequired] string NewPassword);

public static class StaffAdministrationEndpoints
{
    public static RouteGroupBuilder MapStaffAdministrationEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/me/access", async ([FromServices] ICurrentUser user, [FromServices] IStaffAccessService access, CancellationToken token) =>
            TypedResults.Ok(await access.ResolveAsync(user.UserId ?? throw new ForbiddenException(), token) ?? throw new ForbiddenException()))
            .RequireAuthorization(PolicyNames.StaffOnly).WithTags("Auth").WithName("getMyStaffAccess")
            .WithSummary("Quyền và phạm vi cơ sở hiện hành").WithDescription("Không lấy quyền từ tên vai trò; server kiểm lại mỗi request.");
        v1.MapPost("/me/password", async (ChangeMyPasswordRequest request, [FromServices] ICurrentUser user,
            [FromServices] IStaffAdministration staff, CancellationToken token) =>
        {
            await staff.ChangeOwnPasswordAsync(Actor(user), request.CurrentPassword ?? "", request.NewPassword ?? "", token);
            return TypedResults.NoContent();
        }).RequireAuthorization(PolicyNames.StaffOnly).RequireRateLimiting(RateLimitPolicies.Login).WithTags("Auth").WithName("changeMyPassword")
            .WithSummary("Tự đổi mật khẩu của tài khoản đang đăng nhập")
            .WithDescription("Cần mật khẩu hiện tại; thu hồi mọi phiên, kể cả phiên đang dùng, nên phải đăng nhập lại.")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(429);
        RouteGroupBuilder owner = v1.MapGroup("/owner").RequireAuthorization(PolicyNames.OwnerOnly).WithTags("Owner");
        owner.MapGet("/permissions", () => TypedResults.Ok(PermissionCatalog.Definitions))
            .WithName("getPermissionCatalog").WithSummary("Danh sách quyền được hệ thống hỗ trợ").WithDescription("Chỉ cấp quyền thuộc catalog này.").ProducesOwnerProblems();
        owner.MapGet("/roles", async ([FromServices] ICurrentUser actor, [FromServices] IStaffAdministration staff, CancellationToken token) =>
            TypedResults.Ok(await staff.RolesAsync(Actor(actor), token)))
            .WithName("listStaffRoles").WithSummary("Vai trò của chuỗi và vai trò Admin được bảo vệ").WithDescription("Vai trò tuỳ chỉnh có ID ổn định, tên có thể đổi.").ProducesOwnerProblems();
        owner.MapPost("/roles", async (StaffRoleRequest request, [FromServices] ICurrentUser actor, [FromServices] IStaffAdministration staff, CancellationToken token) =>
        {
            StaffRoleDto role = await staff.SaveRoleAsync(Actor(actor), null, new(request.Name ?? "", request.Permissions ?? []), token);
            return TypedResults.Created($"/api/v1/owner/roles/{role.Id}", role);
        }).WithName("createStaffRole").WithSummary("Tạo vai trò tuỳ chỉnh").WithDescription("Không cấp quyền vượt quyền hiện có của người thực hiện.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(409);
        owner.MapPut("/roles/{roleId:guid}", async (Guid roleId, StaffRoleRequest request, [FromServices] ICurrentUser actor,
            [FromServices] IStaffAdministration staff, CancellationToken token) =>
            TypedResults.Ok(await staff.SaveRoleAsync(Actor(actor), roleId, new(request.Name ?? "", request.Permissions ?? []), token)))
            .WithName("updateStaffRole").WithSummary("Đổi tên và quyền của vai trò").WithDescription("Không sửa Admin; quyền thu hồi có hiệu lực với phiên cũ.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        owner.MapGet("/staff", async ([FromServices] ICurrentUser actor, [FromServices] IStaffAdministration staff, CancellationToken token) =>
            TypedResults.Ok(await staff.AccountsAsync(Actor(actor), token)))
            .WithName("listStaffAccounts").WithSummary("Tài khoản trong phạm vi được quản trị").WithDescription("Không trả mật khẩu hoặc hash mật khẩu.").ProducesOwnerProblems();
        owner.MapPost("/staff", async (CreateStaffRequest request, [FromServices] ICurrentUser actor, [FromServices] IStaffAdministration staff, CancellationToken token) =>
        {
            StaffAccountDto account = await staff.CreateAsync(Actor(actor), new(request.Identifier ?? "", request.DisplayName ?? "", request.Password ?? "", request.RoleId, request.BranchIds ?? []), token);
            return TypedResults.Created($"/api/v1/owner/staff/{account.Id}", account);
        }).WithName("createStaffAccount").WithSummary("Tạo tài khoản và giao một hoặc nhiều cơ sở").WithDescription("Role và cơ sở phải cùng chuỗi, trong quyền của người thực hiện.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        owner.MapPut("/staff/{userId:guid}", async (Guid userId, UpdateStaffRequest request, [FromServices] ICurrentUser actor,
            [FromServices] IStaffAdministration staff, CancellationToken token) =>
            TypedResults.Ok(await staff.UpdateAsync(Actor(actor), userId, new(request.DisplayName ?? "", request.RoleId, request.BranchIds ?? [], request.IsActive), token)))
            .WithName("updateStaffAccount").WithSummary("Phân công, đổi vai trò, khoá hoặc mở tài khoản").WithDescription("Thu hồi phiên cũ khi phân công thay đổi; không sửa tài khoản chủ chuỗi.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(404);
        owner.MapPost("/staff/{userId:guid}/reset-password", async (Guid userId, ResetStaffPasswordRequest request,
            [FromServices] ICurrentUser actor, [FromServices] IStaffAdministration staff, CancellationToken token) =>
        {
            await staff.ResetPasswordAsync(Actor(actor), userId, request.Password ?? "", token);
            return TypedResults.NoContent();
        }).WithName("resetStaffPassword").WithSummary("Đặt lại mật khẩu một tài khoản cụ thể").WithDescription("Thu hồi JWT và refresh session cũ; không chọn tài khoản theo cơ sở.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(404);
        owner.MapDelete("/roles/{roleId:guid}", async Task<NoContent> (Guid roleId, [FromServices] ICurrentUser actor,
            [FromServices] IStaffAdministration staff, CancellationToken token) =>
        {
            await staff.DeleteRoleAsync(Actor(actor), roleId, token);
            return TypedResults.NoContent();
        }).WithName("deleteStaffRole").WithSummary("Xóa vai trò tuỳ chỉnh (xóa mềm)")
            .WithDescription("409 khi vai trò còn gán cho tài khoản; không xóa được Admin.")
            .ProducesOwnerProblems().ProducesProblem(404).ProducesProblem(409);
        owner.MapDelete("/staff/{userId:guid}", async Task<NoContent> (Guid userId, [FromServices] ICurrentUser actor,
            [FromServices] IStaffAdministration staff, CancellationToken token) =>
        {
            await staff.DeleteAccountAsync(Actor(actor), userId, token);
            return TypedResults.NoContent();
        }).WithName("deleteStaffAccount").WithSummary("Xóa tài khoản (xóa mềm, thu hồi phiên)")
            .WithDescription("Tài khoản ẩn khỏi danh sách, không đăng nhập được, tên đăng nhập được giải phóng; không xóa chủ chuỗi hay chính mình.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(404);
        return v1;
    }

    private static Guid Actor(ICurrentUser actor) => actor.UserId ?? throw new ForbiddenException();
}
