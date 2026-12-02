using Bepthaymao.Domain.Menu;
using Bepthaymao.Domain.Shop;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Bepthaymao.Infrastructure.Seeding;

/// <summary>
/// Thực đơn, banner và đoạn giới thiệu mẫu cho môi trường Development; chỉ tạo khi Owner chưa có món (idempotent).
/// Tên, giá và nội dung là dữ liệu mẫu, chủ quán thay bằng dữ liệu thật.
/// </summary>
public sealed class MenuSampleSeeder(AppDbContext db, TimeProvider clock)
{
    // Ảnh tự host trên web khách (frontend public/images/mon); chỉ món có ảnh khớp mới gắn, món khác để null.
    private const string _xoiGaImage = "/images/mon/xoi-ga-bat.jpg";

    private static readonly (string Name, string Description, long Price, DishCategory Category, bool Featured)[] _dishes =
    [
        ("Xôi xéo", "Nếp vàng, đậu xanh, hành phi giòn.", 25000, DishCategory.XoiMan, false),
        ("Xôi gà xé", "Gà luộc xé, nước mỡ hành, dưa góp.", 40000, DishCategory.XoiMan, true),
        ("Xôi lạp xưởng", "Lạp xưởng áp chảo, ruốc, hành phi.", 35000, DishCategory.XoiMan, false),
        ("Xôi pate chả", "Pate gan, chả lụa, dưa góp.", 35000, DishCategory.XoiMan, false),
        ("Xôi gấc", "Nếp gấc đỏ, dừa nạo, chút đường.", 30000, DishCategory.XoiNgot, true),
        ("Xôi lá dứa", "Nếp lá dứa thơm, đậu xanh.", 25000, DishCategory.Chay, false),
        ("Xôi đỗ đen", "Nếp cái hoa vàng, muối vừng.", 20000, DishCategory.Chay, false),
    ];

    public async Task<int> SeedAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        if (await db.Dishes.AnyAsync(dish => dish.OwnerId == ownerId, cancellationToken)) return 0;
        DateTimeOffset now = clock.GetUtcNow();
        List<Dish> dishes = [.. _dishes.Select((dish, index) => Dish.Create(Guid.CreateVersion7(), ownerId,
            new DishDetails(dish.Name, dish.Description, dish.Price, dish.Name == "Xôi gà xé" ? _xoiGaImage : null,
                dish.Category, dish.Featured, index), now))];
        db.Dishes.AddRange(dishes);
        Dish featured = dishes.First(dish => dish.Name == "Xôi gấc");
        db.ShopBanners.AddRange(
            ShopBanner.Create(Guid.CreateVersion7(), ownerId, new("Bếp Thầy Mao", "Xôi nóng giao tận nơi từ 3 cơ sở.", "/images/mon/xoi-ga-hop.jpg", null, 0, true), now),
            ShopBanner.Create(Guid.CreateVersion7(), ownerId, new("Xôi gấc", "Món quán giới thiệu tuần này.", null, featured.Id, 1, true), now),
            ShopBanner.Create(Guid.CreateVersion7(), ownerId, new("Đặt xôi trong 3 bước", "Chọn món, chọn cơ sở, quét QR.", "/images/mon/xoi-xa-xiu-hop.jpg", null, 2, true), now));
        if (!await db.ShopAbouts.AnyAsync(about => about.OwnerId == ownerId, cancellationToken))
            db.ShopAbouts.Add(ShopAbout.Create(ownerId, "Đoạn giới thiệu mẫu: quán xôi gia đình, nấu mỗi sáng tại từng cơ sở. Chủ quán thay bằng câu chuyện thật.", now));
        Guid? secondBranch = await db.Branches.IgnoreQueryFilters([AppDbContext.BranchScope])
            .Where(branch => branch.OwnerId == ownerId).OrderBy(branch => branch.Name).Skip(1).Select(branch => (Guid?)branch.Id).FirstOrDefaultAsync(cancellationToken);
        if (secondBranch is Guid branchId)
            db.BranchDishes.Add(BranchDish.Create(branchId, dishes.First(dish => dish.Name == "Xôi pate chả").Id, false, now));
        await db.SaveChangesAsync(cancellationToken);
        return dishes.Count;
    }

    private static readonly (PolicyKind Kind, string Body)[] _samplePolicies =
    [
        (PolicyKind.Terms, "Khi đặt món tại Bếp Thầy Mao, khách hàng xác nhận thông tin người nhận và địa chỉ giao hàng là chính xác. Đơn hàng chỉ được bếp tiếp nhận và chế biến sau khi thanh toán thành công."),
        (PolicyKind.Privacy, "Bếp Thầy Mao chỉ thu thập tên, số điện thoại và địa chỉ giao hàng để xử lý đơn và giao tận nơi. Thông tin không chia sẻ cho bên thứ ba ngoài đơn vị vận chuyển nếu cần."),
        (PolicyKind.Delivery, "Đơn đặt trong giờ mở cửa được chế biến và giao nóng từ cơ sở gần nhất theo bán kính phục vụ. Phí giao hàng được thông báo hoặc thanh toán riêng khi nhận hàng tùy khu vực."),
        (PolicyKind.Payment, "Hỗ trợ thanh toán chuyển khoản VietQR theo mã đơn hàng trên hệ thống. Đơn hàng chờ thanh toán quá thời hạn sẽ tự động hủy."),
        (PolicyKind.Refund, "Nếu món giao sai, thiếu hoặc không đạt chất lượng do lỗi từ bếp, khách hàng vui lòng liên hệ cơ sở trong vòng 30 phút kể từ khi nhận hàng để được đổi món mới hoặc hoàn tiền."),
        (PolicyKind.Complaint, "Mọi phản ánh về chất lượng món ăn hoặc thái độ phục vụ xin gửi trực tiếp tới số hotline của cơ sở trên đơn hàng để được giải quyết trong ngày."),
    ];

    public async Task<int> SeedPoliciesAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        HashSet<PolicyKind> existing = [.. await db.ShopPolicies
            .Where(policy => policy.OwnerId == ownerId)
            .Select(policy => policy.Kind)
            .ToListAsync(cancellationToken)];
        DateTimeOffset now = clock.GetUtcNow();
        int added = 0;
        foreach ((PolicyKind kind, string body) in _samplePolicies)
        {
            if (existing.Contains(kind)) continue;
            db.ShopPolicies.Add(ShopPolicy.Create(ownerId, kind, body, now));
            added++;
        }
        if (added > 0) await db.SaveChangesAsync(cancellationToken);
        return added;
    }
}
