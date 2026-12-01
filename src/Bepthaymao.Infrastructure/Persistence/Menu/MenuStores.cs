using Bepthaymao.Application.Menu;
using Bepthaymao.Application.Orders;
using Bepthaymao.Application.Shop;
using Bepthaymao.Domain.Menu;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Domain.Shop;
using Microsoft.EntityFrameworkCore;

namespace Bepthaymao.Infrastructure.Persistence.Menu;

internal sealed class MenuStore(AppDbContext context) : IMenuStore
{
    public async Task<IReadOnlyList<Dish>> ListDishesAsync(Guid? ownerId, CancellationToken cancellationToken) =>
        await context.Dishes.Include(dish => dish.CategoryDefinition).Where(dish => dish.DeletedAt == null && (ownerId == null ? dish.CategoryDefinition == null || dish.CategoryDefinition.IsActive : dish.OwnerId == ownerId)).ToListAsync(cancellationToken);

    public Task<Dish?> FindDishAsync(Guid dishId, CancellationToken cancellationToken) =>
        context.Dishes.Include(dish => dish.CategoryDefinition).FirstOrDefaultAsync(dish => dish.Id == dishId && dish.DeletedAt == null, cancellationToken);

    public Task<MenuCategory?> FindCategoryAsync(Guid id, CancellationToken cancellationToken) =>
        context.MenuCategories.FirstOrDefaultAsync(category => category.Id == id, cancellationToken);

    public void AddDish(Dish dish) => context.Dishes.Add(dish);

    public async Task<IReadOnlyList<ActiveBranchInfo>> ListActiveBranchesAsync(CancellationToken cancellationToken) =>
        await context.Branches.AsNoTracking().IgnoreQueryFilters([AppDbContext.BranchScope]).Where(branch => branch.IsActive)
            .OrderBy(branch => branch.CreatedAt).ThenBy(branch => branch.Id)
            .Select(branch => new ActiveBranchInfo(branch.Id, branch.OwnerId, branch.Name, branch.Address, branch.Lat, branch.Lng,
                branch.OpenTime, branch.CloseTime, branch.BankCode, branch.BankAccountNo, branch.CreatedAt, branch.QrProvider))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<BranchDish>> ListUnavailableAsync(CancellationToken cancellationToken) =>
        await context.BranchDishes.AsNoTracking().IgnoreQueryFilters([AppDbContext.BranchScope]).Where(state => !state.IsAvailable)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<BranchDish>> ListBranchStatesAsync(Guid branchId, CancellationToken cancellationToken) =>
        await context.BranchDishes.Where(state => state.BranchId == branchId).ToListAsync(cancellationToken);

    public Task<BranchDish?> FindBranchStateAsync(Guid branchId, Guid dishId, CancellationToken cancellationToken) =>
        context.BranchDishes.FirstOrDefaultAsync(state => state.BranchId == branchId && state.DishId == dishId, cancellationToken);

    public void AddBranchState(BranchDish state) => context.BranchDishes.Add(state);

    public async Task<IReadOnlyDictionary<Guid, long>> PaidQuantitiesAsync(CancellationToken cancellationToken) =>
        await context.DishStats.AsNoTracking().IgnoreQueryFilters([AppDbContext.BranchScope]).GroupBy(stat => stat.DishId)
            .Select(group => new { Id = group.Key, Quantity = group.Sum(stat => stat.OrderCount) })
            .ToDictionaryAsync(value => value.Id, value => value.Quantity, cancellationToken);

}

internal sealed class ShopStore(AppDbContext context) : IShopStore
{
    public async Task<IReadOnlyList<ShopBanner>> ListBannersAsync(Guid? ownerId, CancellationToken cancellationToken) =>
        await context.ShopBanners.Where(banner => ownerId == null || banner.OwnerId == ownerId).ToListAsync(cancellationToken);

    public Task<ShopBanner?> FindBannerAsync(Guid bannerId, CancellationToken cancellationToken) =>
        context.ShopBanners.FirstOrDefaultAsync(banner => banner.Id == bannerId, cancellationToken);

    public void AddBanner(ShopBanner banner) => context.ShopBanners.Add(banner);

    public void RemoveBanner(ShopBanner banner) => context.ShopBanners.Remove(banner);

    public Task<ShopAbout?> FindAboutAsync(Guid? ownerId, CancellationToken cancellationToken) =>
        context.ShopAbouts.Where(about => ownerId == null || about.OwnerId == ownerId)
            .OrderByDescending(about => about.UpdatedAt).FirstOrDefaultAsync(cancellationToken);

    public void AddAbout(ShopAbout about) => context.ShopAbouts.Add(about);
}

internal sealed class OrderStore(AppDbContext context) : IOrderStore
{
    public async Task LockOrderAsync(string code, CancellationToken cancellationToken) =>
        await context.Database.ExecuteSqlAsync($"SELECT id FROM orders WHERE code = {code} FOR UPDATE", cancellationToken);

    public async Task LockOrderByIdAsync(Guid orderId, CancellationToken cancellationToken) =>
        await context.Database.ExecuteSqlAsync($"SELECT id FROM orders WHERE id = {orderId} FOR UPDATE", cancellationToken);

    public Task<Order?> FindByIdAsync(Guid orderId, CancellationToken cancellationToken) =>
        context.Orders.Include(order => order.Items).FirstOrDefaultAsync(order => order.Id == orderId, cancellationToken);

    public Task<bool> CodeExistsAsync(string code, CancellationToken cancellationToken) =>
        context.Orders.IgnoreQueryFilters([AppDbContext.BranchScope]).AnyAsync(order => order.Code == code, cancellationToken);

    public void Add(Order order) => context.Orders.Add(order);

    public void AddStatusChange(OrderStatusChange change) => context.OrderStatusChanges.Add(change);

    public Task<Order?> FindByCodeAsync(string code, CancellationToken cancellationToken) =>
        context.Orders.IgnoreQueryFilters([AppDbContext.BranchScope]).Include(order => order.Items)
            .FirstOrDefaultAsync(order => order.Code == code, cancellationToken);

    public async Task<(IReadOnlyList<Order> Items, int Total)> SearchAsync(OrderSearch search, int skip, int take,
        CancellationToken cancellationToken)
    {
        IQueryable<Order> query = context.Orders.AsNoTracking()
            .Where(order => (search.BranchId == null || order.BranchId == search.BranchId) && (search.Status == null || order.Status == search.Status)
                && (search.PaymentStatus == null
                    || (search.PaymentStatus == PaymentStatus.Paid
                        ? (order.PaymentStatus == PaymentStatus.Paid || order.PaymentStatus == PaymentStatus.LatePaid)
                        : order.PaymentStatus == search.PaymentStatus))
                && (search.CreatedFrom == null || order.CreatedAt >= search.CreatedFrom)
                && (search.CreatedBefore == null || order.CreatedAt < search.CreatedBefore));
        if (!string.IsNullOrWhiteSpace(search.Q))
        {
            string like = $"%{search.Q.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
            query = query.Where(order => EF.Functions.ILike(order.Code, like, "\\") || EF.Functions.ILike(order.CustomerPhone, like, "\\")
                || EF.Functions.ILike(order.CustomerName, like, "\\"));
        }
        int total = await query.CountAsync(cancellationToken);
        List<Order> items = await query.Include(order => order.Items).OrderByDescending(order => order.CreatedAt).ThenBy(order => order.Id)
            .Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<IReadOnlyList<Order>> ListAsync(Guid? branchId, OrderStatus? status, PaymentStatus? paymentStatus, int page, int pageSize,
        CancellationToken cancellationToken) =>
        await context.Orders.AsNoTracking().Include(order => order.Items)
            .Where(order => (branchId == null || order.BranchId == branchId) && (status == null || order.Status == status)
                && (paymentStatus == null
                    || (paymentStatus == PaymentStatus.Paid
                        ? (order.PaymentStatus == PaymentStatus.Paid || order.PaymentStatus == PaymentStatus.LatePaid)
                        : order.PaymentStatus == paymentStatus)))
            .OrderByDescending(order => order.Status == OrderStatus.Paid && order.AbandonedAlertedAt != null)
            .ThenBy(order => order.Status == OrderStatus.Paid && order.AbandonedAlertedAt != null ? order.PaidRecordedAt : null)
            .ThenByDescending(order => order.CreatedAt)
            .ThenBy(order => order.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, OrderBranchInfo>> BranchesAsync(IEnumerable<Guid> branchIds, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. branchIds];
        return await context.Branches.AsNoTracking().IgnoreQueryFilters([AppDbContext.BranchScope]).Where(branch => ids.Contains(branch.Id))
            .Select(branch => new OrderBranchInfo(branch.Id, branch.Name, branch.BankCode, branch.BankAccountNo, branch.QrProvider))
            .ToDictionaryAsync(branch => branch.Id, cancellationToken);
    }

    public async Task LockDedupeAsync(string dedupeHash, Guid? idempotencyKey, CancellationToken cancellationToken)
    {
        if (idempotencyKey is Guid key)
        {
            string keyLock = "orders:idempotency:" + key.ToString("N");
            await context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({keyLock}, 0))", cancellationToken);
        }
        string contentLock = "orders:dedupe:" + dedupeHash;
        await context.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({contentLock}, 0))", cancellationToken);
    }

    public Task<Order?> FindByIdempotencyKeyAsync(Guid key, CancellationToken cancellationToken) =>
        context.Orders.IgnoreQueryFilters([AppDbContext.BranchScope]).Include(order => order.Items)
            .FirstOrDefaultAsync(order => order.IdempotencyKey == key, cancellationToken);

    public Task<Order?> FindRecentPendingByDedupeHashAsync(string dedupeHash, DateTimeOffset since, CancellationToken cancellationToken) =>
        context.Orders.IgnoreQueryFilters([AppDbContext.BranchScope]).Include(order => order.Items)
            .Where(order => order.DedupeHash == dedupeHash && order.Status == OrderStatus.PendingPayment && order.CreatedAt >= since)
            .OrderByDescending(order => order.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
}
