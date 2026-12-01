using Bepthaymao.Api.Security;
using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Messaging;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Auth;
using Bepthaymao.Application.Branches.Owner;
using Bepthaymao.Application.Branches.Owner.ListOwnerBranches;
using Bepthaymao.Application.Menu;
using Bepthaymao.Application.Orders;
using Bepthaymao.Application.Shop;
using Bepthaymao.Application.Telegram;
using Bepthaymao.Domain.Menu;
using Bepthaymao.Domain.Orders;

using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Lists;

public sealed record ActiveListFilter([FromQuery(Name = "page")] int? Page, [FromQuery(Name = "pageSize")] int? PageSize, [FromQuery(Name = "q")] string? Q, [FromQuery(Name = "isActive")] bool? IsActive) : IListFilter;

public sealed record DishListFilter([FromQuery(Name = "page")] int? Page, [FromQuery(Name = "pageSize")] int? PageSize, [FromQuery(Name = "q")] string? Q, [FromQuery(Name = "categoryId")] Guid? CategoryId, [FromQuery(Name = "isFeatured")] bool? IsFeatured, [FromQuery(Name = "soldOutSomewhere")] bool? SoldOutSomewhere) : IListFilter;

public sealed record StockListFilter([FromQuery(Name = "page")] int? Page, [FromQuery(Name = "pageSize")] int? PageSize, [FromQuery(Name = "q")] string? Q, [FromQuery(Name = "categoryId")] Guid? CategoryId, [FromQuery(Name = "isAvailable")] bool? IsAvailable) : IListFilter;

public sealed record OwnerStockListFilter([FromRoute(Name = "branchId")] Guid BranchId, [FromQuery(Name = "page")] int? Page, [FromQuery(Name = "pageSize")] int? PageSize, [FromQuery(Name = "q")] string? Q, [FromQuery(Name = "categoryId")] Guid? CategoryId, [FromQuery(Name = "isAvailable")] bool? IsAvailable) : IListFilter;

public sealed record StaffListFilter([FromQuery(Name = "page")] int? Page, [FromQuery(Name = "pageSize")] int? PageSize, [FromQuery(Name = "q")] string? Q, [FromQuery(Name = "roleId")] Guid? RoleId, [FromQuery(Name = "branchId")] Guid? BranchId, [FromQuery(Name = "isActive")] bool? IsActive) : IListFilter;

public sealed record OrderListFilter([FromQuery(Name = "page")] int? Page, [FromQuery(Name = "pageSize")] int? PageSize, [FromQuery(Name = "q")] string? Q, [FromQuery(Name = "branchId")] Guid? BranchId, [FromQuery(Name = "status")] OrderStatus? Status, [FromQuery(Name = "paymentStatus")] PaymentStatus? PaymentStatus, [FromQuery(Name = "from")] DateOnly? From, [FromQuery(Name = "to")] DateOnly? To) : IListFilter;

public sealed record TelegramListFilter([FromQuery(Name = "page")] int? Page, [FromQuery(Name = "pageSize")] int? PageSize, [FromQuery(Name = "q")] string? Q, [FromQuery(Name = "isLinked")] bool? IsLinked) : IListFilter;

/// <summary>Endpoint /page và /export của mọi danh sách admin nạp trong bộ nhớ; endpoint danh sách cũ giữ nguyên.</summary>
internal static class AdminListRegistrations
{
    private static readonly ListColumn<BranchResponse>[] _branches =
    [
        new("Tên cơ sở", b => b.Name),
        new("Địa chỉ", b => b.Address),
        new("Điện thoại", b => b.Phone),
        new("Giờ mở cửa", b => $"{b.OpenTime} - {b.CloseTime}"),
        new("Quản lý", b => b.ManagerIdentifier),
        new("Nhận đơn", b => b.IsActive, ExcelFormat.YesNo),
        new("Telegram", b => b.TelegramChatId is null ? "Chưa liên kết" : "Đã liên kết"),
    ];

    private static readonly ListColumn<MenuCategoryDto>[] _categories =
    [
        new("Tên danh mục", c => c.Name),
        new("Loại", c => c.IsAddon ? "Đồ ăn kèm" : "Món chính"),
        new("Thứ tự", c => c.SortOrder, ExcelFormat.Number),
        new("Hiển thị", c => c.IsActive, ExcelFormat.YesNo),
    ];

    private static readonly ListColumn<DishDto>[] _dishes =
    [
        new("Tên món", d => d.Name),
        new("Danh mục", d => d.CategoryInfo?.Name ?? CategoryName(d.Category)),
        new("Giá", d => d.Price, ExcelFormat.Money),
        new("Nổi bật", d => d.IsFeatured, ExcelFormat.YesNo),
        new("Thứ tự", d => d.SortOrder, ExcelFormat.Number),
        new("Đã bán", d => d.OrderCount, ExcelFormat.Number),
        new("Cơ sở đang hết", d => d.UnavailableBranchCount, ExcelFormat.Number),
        new("Mô tả", d => d.Description),
    ];

    private static readonly ListColumn<BannerDto>[] _banners =
    [
        new("Tiêu đề", b => b.Title),
        new("Nội dung", b => b.Body),
        new("Thứ tự", b => b.SortOrder, ExcelFormat.Number),
        new("Đang hiện", b => b.IsActive, ExcelFormat.YesNo),
    ];

    private static readonly ListColumn<BranchDishDto>[] _stock =
    [
        new("Tên món", d => d.Name),
        new("Danh mục", d => d.CategoryInfo?.Name ?? CategoryName(d.Category)),
        new("Giá", d => d.Price, ExcelFormat.Money),
        new("Còn món", d => d.IsAvailable, ExcelFormat.YesNo),
    ];

    private static readonly ListColumn<StaffAccountDto>[] _staff =
    [
        new("Tên đăng nhập", s => s.Identifier),
        new("Tên hiển thị", s => s.DisplayName),
        new("Vai trò", s => s.RoleName),
        new("Cơ sở", s => s.IsAdmin ? "Mọi cơ sở" : string.Join(", ", s.Branches.Select(b => b.Name))),
        new("Đang hoạt động", s => s.IsActive, ExcelFormat.YesNo),
    ];

    private static readonly ListColumn<StaffRoleDto>[] _roles =
    [
        new("Vai trò", r => r.Name),
        new("Số quyền", r => r.Permissions.Count, ExcelFormat.Number),
        new("Quyền", r => string.Join(", ", r.Permissions)),
        new("Số tài khoản", r => r.AssignedAccounts, ExcelFormat.Number),
        new("Được bảo vệ", r => r.IsProtected, ExcelFormat.YesNo),
    ];

    private static readonly ListColumn<TelegramConnectionDto>[] _telegram =
    [
        new("Cơ sở", t => t.BranchName),
        new("Group Telegram", t => t.ChatTitle),
        new("Trạng thái", t => t.ChatId is null ? "Chưa liên kết" : t.Status ?? "Đã liên kết"),
        new("Lỗi gần nhất", t => t.LastError),
    ];

    private static readonly ListColumn<OrderDto>[] _orders =
    [
        new("Mã đơn", o => o.Code),
        new("Đặt lúc", o => o.CreatedAt, ExcelFormat.DateTime),
        new("Cơ sở", o => o.BranchName),
        new("Khách hàng", o => o.CustomerName),
        new("Điện thoại", o => o.CustomerPhone),
        new("Địa chỉ giao", o => o.DeliveryAddress),
        new("Món", o => string.Join(", ", o.Items.Select(item => $"{item.Quantity} x {item.DishName}"))),
        new("Tiền món", o => o.ItemsTotal, ExcelFormat.Money),
        new("Trạng thái", o => OrderStatusName(o.Status)),
        new("Thanh toán", o => PaymentName(o.PaymentStatus)),
        new("Ngày giao", o => o.DeliveryDate, ExcelFormat.Date),
        new("Ghi chú", o => o.Note),
    ];

    public static RouteGroupBuilder MapAdminListEndpoints(this RouteGroupBuilder v1)
    {
        RouteGroupBuilder owner = v1.MapGroup("/owner").WithTags("Owner").RequireAuthorization(PolicyNames.OwnerOnly);
        owner.MapAdminList<BranchResponse, ActiveListFilter>("/branches", "listOwnerBranches", "Cơ sở", _branches,
            async (filter, services, token) => (await Query<ListOwnerBranchesQuery, IReadOnlyList<BranchResponse>>(services, new(), token))
                .Where(b => filter.IsActive is not bool active || b.IsActive == active));

        owner.MapAdminList<MenuCategoryDto, ActiveListFilter>("/menu/categories", "listOwnerCategories", "Danh mục", _categories,
            async (filter, services, token) =>
            {
                Guid ownerId = services.GetRequiredService<ICurrentUser>().OwnerId ?? throw new ForbiddenException();
                IReadOnlyList<MenuCategoryDto> rows = await services.GetRequiredService<ICategoryCatalog>().ListAsync(ownerId, token);
                return rows.Where(c => filter.IsActive is not bool active || c.IsActive == active);
            });

        owner.MapAdminList<DishDto, DishListFilter>("/dishes", "listOwnerDishes", "Thực đơn", _dishes,
            async (filter, services, token) => (await Query<ListOwnerDishesQuery, IReadOnlyList<DishDto>>(services, new(), token))
                .Where(d => (filter.CategoryId is not Guid category || d.CategoryInfo?.Id == category)
                    && (filter.IsFeatured is not bool featured || d.IsFeatured == featured)
                    && (filter.SoldOutSomewhere is not bool soldOut || (d.UnavailableBranchCount > 0) == soldOut)));

        owner.MapAdminList<BannerDto, ActiveListFilter>("/shop-content/banners", "listOwnerBanners", "Banner", _banners,
            async (filter, services, token) => (await Query<ListOwnerBannersQuery, IReadOnlyList<BannerDto>>(services, new(), token))
                .Where(b => filter.IsActive is not bool active || b.IsActive == active));

        owner.MapAdminList<BranchDishDto, OwnerStockListFilter>("/branches/{branchId:guid}/dishes", "listOwnerBranchDishes", "Tồn kho", _stock,
            async (filter, services, token) => Stock(await Query<ListBranchDishesQuery, IReadOnlyList<BranchDishDto>>(services, new(filter.BranchId), token),
                filter.CategoryId, filter.IsAvailable));

        owner.MapAdminList<StaffAccountDto, StaffListFilter>("/staff", "listStaffAccounts", "Tài khoản", _staff,
            async (filter, services, token) => (await services.GetRequiredService<IStaffAdministration>().AccountsAsync(Actor(services), token))
                .Where(s => (filter.RoleId is not Guid role || s.RoleId == role)
                    && (filter.BranchId is not Guid branch || s.IsAdmin || s.Branches.Any(b => b.Id == branch))
                    && (filter.IsActive is not bool active || s.IsActive == active)));

        owner.MapAdminList<StaffRoleDto, ListFilter>("/roles", "listStaffRoles", "Vai trò", _roles,
            async (_, services, token) => await services.GetRequiredService<IStaffAdministration>().RolesAsync(Actor(services), token));

        owner.MapAdminList<TelegramConnectionDto, TelegramListFilter>("/telegram/connections", "listTelegramConnections", "Telegram", _telegram,
            async (filter, services, token) => (await services.GetRequiredService<ITelegramAdmin>().ListConnectionsAsync(token))
                .Where(t => filter.IsLinked is not bool linked || (t.ChatId is not null) == linked));

        owner.MapPagedAdminList<OrderDto, OrderListFilter>("/orders", "listOwnerOrders", "Đơn hàng", _orders, Orders);

        RouteGroupBuilder manager = v1.MapGroup("/manager").WithTags("Manager").RequireAuthorization(PolicyNames.ManagerOnly);
        manager.MapPagedAdminList<OrderDto, OrderListFilter>("/orders", "listManagerOrders", "Đơn hàng", _orders, Orders);
        manager.MapAdminList<BranchDishDto, StockListFilter>("/dishes", "listManagerDishes", "Tồn kho", _stock,
            async (filter, services, token) => Stock(await Query<ListBranchDishesQuery, IReadOnlyList<BranchDishDto>>(services, new(null), token),
                filter.CategoryId, filter.IsAvailable));
        return v1;
    }

    private static async Task<(IReadOnlyList<OrderDto> Items, int Total)> Orders(OrderListFilter filter, int skip, int take,
        IServiceProvider services, CancellationToken token)
    {
        OrderPageDto page = await Query<SearchOrdersQuery, OrderPageDto>(services,
            new(filter.BranchId, filter.Status, filter.PaymentStatus, filter.From, filter.To, filter.Q, skip, take), token);
        return (page.Items, page.TotalCount);
    }

    private static string OrderStatusName(OrderStatus status) => status switch
    {
        OrderStatus.PendingPayment => "Chờ thanh toán",
        OrderStatus.Paid => "Đã thanh toán",
        OrderStatus.Accepted => "Đã nhận",
        OrderStatus.Preparing => "Đang làm",
        OrderStatus.Delivering => "Đang giao",
        OrderStatus.Completed => "Hoàn tất",
        OrderStatus.Cancelled => "Đã hủy",
        _ => status.ToString(),
    };

    private static string PaymentName(PaymentStatus status) => status switch
    {
        PaymentStatus.Paid => "Đã thanh toán",
        PaymentStatus.LatePaid => "Thanh toán trễ",
        _ => status.ToString(),
    };

    private static IEnumerable<BranchDishDto> Stock(IEnumerable<BranchDishDto> rows, Guid? categoryId, bool? isAvailable) =>
        rows.Where(d => (categoryId is not Guid category || d.CategoryInfo?.Id == category)
            && (isAvailable is not bool available || d.IsAvailable == available));

    private static Task<TResult> Query<TQuery, TResult>(IServiceProvider services, TQuery query, CancellationToken token)
        where TQuery : IQuery<TResult> =>
        services.GetRequiredService<IQueryHandler<TQuery, TResult>>().Handle(query, token);

    private static Guid Actor(IServiceProvider services) => services.GetRequiredService<ICurrentUser>().UserId ?? throw new ForbiddenException();

    internal static string CategoryName(DishCategory category) => category switch
    {
        DishCategory.XoiMan => "Xôi mặn",
        DishCategory.XoiNgot => "Xôi ngọt",
        _ => "Chay",
    };
}
