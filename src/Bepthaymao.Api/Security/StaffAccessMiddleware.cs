using System.Globalization;
using System.Security.Claims;
using Bepthaymao.Application.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Bepthaymao.Api.Security;

internal sealed record RequestStaffAccess(StaffAccessDto Access, Guid? SelectedBranchId, bool OwnerAllowed)
{
    private const string _key = "bep.staff-access";
    internal static RequestStaffAccess? Read(HttpContext? context) => context?.Items[_key] as RequestStaffAccess;
    internal void Attach(HttpContext context) => context.Items[_key] = this;
}

/// <summary>Resolve current permissions before authorization; old JWTs cannot retain removed scope or privileges.</summary>
internal sealed class StaffAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IStaffAccessService accessService)
    {
        Endpoint? endpoint = context.GetEndpoint();
        if (endpoint is null || endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null || context.User.Identity?.IsAuthenticated != true)
        { await next(context); return; }
        if (!Guid.TryParse(context.User.FindFirstValue("sub"), out Guid userId)) { context.Response.StatusCode = 401; return; }
        StaffAccessDto? access = await accessService.ResolveAsync(userId, context.RequestAborted);
        if (access is null || !long.TryParse(context.User.FindFirstValue("access_version"), NumberStyles.None, CultureInfo.InvariantCulture, out long version)
            || version != access.Version || context.User.IsInRole(nameof(UserRole.Owner)) != access.IsAdmin)
        { context.Response.StatusCode = 401; return; }
        Guid? selected = access.SelectedBranchId;
        if (!access.IsAdmin && context.Request.Headers.TryGetValue("X-Branch-Id", out var requested))
        {
            if (!Guid.TryParse(requested, out Guid branchId) || access.Branches.All(branch => branch.Id != branchId))
            { context.Response.StatusCode = 403; return; }
            selected = branchId;
        }
        string? name = endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
        string? permission = PermissionFor(name, context.Request.Path);
        bool matched = permission is not null && (permission.Length == 0 || permission.Split('|').Any(key => access.Permissions.Contains(key, StringComparer.Ordinal)));
        bool exclusive = name is "createOwnerBranch" or "resetBranchManagerPassword";
        if (!matched || (exclusive && !access.IsAdmin)) { context.Response.StatusCode = 403; return; }
        // /owner/* nhận branchId tuỳ ý và đọc dữ liệu toàn chuỗi: chỉ Admin của đúng chuỗi được vào.
        // Quản lý/nhân viên/vai trò tuỳ chỉnh dùng /manager/*, nơi phạm vi bị khoá vào cơ sở được giao.
        bool ownerAllowed = access.IsAdmin
            && Guid.TryParse(context.User.FindFirstValue("owner_id"), out Guid owner) && owner == access.OwnerId;
        new RequestStaffAccess(access, selected, ownerAllowed).Attach(context);
        await next(context);
    }

    // /page và /export của danh sách admin dùng đúng quyền đọc của endpoint danh sách gốc.
    internal static string? PermissionFor(string? operation, PathString path) => PermissionForOperation(
        operation is not null && operation.EndsWith("Page", StringComparison.Ordinal) ? operation[..^4]
        : operation is not null && operation.EndsWith("Export", StringComparison.Ordinal) ? operation[..^6]
        : operation, path);

    private static string? PermissionForOperation(string? operation, PathString path) => operation switch
    {
        "getMyStaffAccess" or "changeMyPassword" => "",
        "getPermissionCatalog" => "roles.manage",
        "listStaffRoles" => "roles.manage|accounts.read",
        "createStaffRole" or "updateStaffRole" or "deleteStaffRole" => "roles.manage",
        "listStaffAccounts" => "accounts.read",
        "createStaffAccount" or "updateStaffAccount" or "resetStaffPassword" or "deleteStaffAccount" => "accounts.manage",
        "listManagerOrders" or "listOwnerOrders" or "listManagerNotifications" or "listOwnerNotifications" => "orders.read",
        "changeOrderStatus" or "changeOwnerOrderStatus" => "orders.process|orders.cancel",
        "getOwnerOverview" or "getManagerOverview" or "listOwnerPayments" or "listManagerPayments" => "reports.read",
        "setOwnerOrderInternalNote" or "setManagerOrderInternalNote" => "orders.process",
        "getBranchPrinter" or "saveBranchPrinter" or "rotateBranchPrinterKey" or "testBranchPrinter" or "previewBranchPrinter"
            or "downloadPrinterBridge" => "branches.manage",
        "getOwnerReceiptLookup" or "getManagerReceiptLookup" => "orders.read",
        "queueOwnerReceipt" or "queueManagerReceipt" => "orders.process",
        "confirmOrderPayment" => "payments.confirm",
        "listOwnerBranches" or "getOwnerBranch" or "getManagerBranchSettings" => "branches.read",
        "updateManagerBranchSettings" => "branches.update",
        "createOwnerBranch" or "updateOwnerBranch" or "resetBranchManagerPassword" => "branches.manage",
        "listManagerDishes" or "listOwnerBranchDishes" => "stock.read",
        "setManagerDishAvailability" or "setOwnerDishAvailability" or "setManagerDishesAvailability" or "setOwnerDishesAvailability" => "stock.update",
        "listOwnerDishes" or "createOwnerDish" or "updateOwnerDish" or "deleteOwnerDish" or "reorderOwnerDishes" or "presignMediaUpload"
            or "listOwnerCategories" or "createOwnerCategory" or "updateOwnerCategory" or "reorderOwnerCategories" or "deleteOwnerCategory" => "menu.manage",
        "listOwnerBanners" or "createOwnerBanner" or "updateOwnerBanner" or "deleteOwnerBanner" or "updateOwnerAbout"
            or "getOwnerLegal" or "updateOwnerLegal" or "updateOwnerPolicy" => "content.manage",
        "createTelegramLinkCode" or "getMyTelegramLink" or "unlinkMyTelegram" => "telegram.self",
        "listTelegramConnections" or "listTelegramDiscoveredChats" or "linkBranchTelegram" or "unlinkBranchTelegram"
            or "testBranchTelegram" or "listTelegramLinkedUsers" or "unlinkTelegramUser" => "telegram.manage",
        _ => path.StartsWithSegments("/api/hubs/staff") ? "orders.read" : null,
    };
}
