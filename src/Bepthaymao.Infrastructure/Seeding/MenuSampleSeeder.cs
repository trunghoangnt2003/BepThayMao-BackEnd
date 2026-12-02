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

    private static readonly string[] _legacyShortBodies =
    [
        "Khi đặt món tại Bếp Thầy Mao, khách hàng xác nhận thông tin người nhận và địa chỉ giao hàng là chính xác. Đơn hàng chỉ được bếp tiếp nhận và chế biến sau khi thanh toán thành công.",
        "Bếp Thầy Mao chỉ thu thập tên, số điện thoại và địa chỉ giao hàng để xử lý đơn và giao tận nơi. Thông tin không chia sẻ cho bên thứ ba ngoài đơn vị vận chuyển nếu cần.",
        "Đơn đặt trong giờ mở cửa được chế biến và giao nóng từ cơ sở gần nhất theo bán kính phục vụ. Phí giao hàng được thông báo hoặc thanh toán riêng khi nhận hàng tùy khu vực.",
        "Hỗ trợ thanh toán chuyển khoản VietQR theo mã đơn hàng trên hệ thống. Đơn hàng chờ thanh toán quá thời hạn sẽ tự động hủy.",
        "Nếu món giao sai, thiếu hoặc không đạt chất lượng do lỗi từ bếp, khách hàng vui lòng liên hệ cơ sở trong vòng 30 phút kể từ khi nhận hàng để được đổi món mới hoặc hoàn tiền.",
        "Mọi phản ánh về chất lượng món ăn hoặc thái độ phục vụ xin gửi trực tiếp tới số hotline của cơ sở trên đơn hàng để được giải quyết trong ngày.",
    ];

    private static readonly (PolicyKind Kind, string Body)[] _samplePolicies =
    [
        (PolicyKind.Terms, """
1. Phạm vi áp dụng và chấp nhận điều khoản
Điều khoản sử dụng này áp dụng cho toàn bộ khách hàng truy cập website đặt món trực tuyến của Bếp Thầy Mao, bao gồm việc xem thực đơn, đặt món, tra cứu đơn hàng và sử dụng các tiện ích liên quan. Khi nhấn xác nhận đặt đơn, khách hàng đồng ý tuân thủ các quy định được nêu dưới đây.

2. Điều kiện đặt món và thông tin đơn hàng
- Khách hàng cần cung cấp chính xác họ tên người nhận, số điện thoại liên hệ đang hoạt động và địa chỉ giao hàng cụ thể (số nhà, ngõ/ngách, tòa nhà, ghi chú cổng nhận nếu có).
- Khách hàng có trách nhiệm kiểm tra kỹ danh sách món ăn, số lượng, món ăn kèm (topping), cơ sở phục vụ và tổng tiền trước khi gửi đơn.
- Bếp Thầy Mao có quyền từ chối hoặc liên hệ xác minh lại đối với các đơn hàng có dấu hiệu sai lệch thông tin, địa chỉ ngoài phạm vi phục vụ hoặc có giá trị bất thường.

3. Tiếp nhận và xác nhận đơn hàng
- Đơn hàng chỉ chính thức được đưa vào hàng chờ chế biến của bếp sau khi hệ thống ghi nhận thanh toán thành công (đối với đơn chuyển khoản VietQR) hoặc được nhân viên xác nhận hợp lệ.
- Trong trường hợp một món tạm hết nguyên liệu tại cơ sở đã chọn sau thời điểm đặt, nhân viên cơ sở sẽ chủ động gọi điện thông báo để khách hàng chọn món thay thế tương đương hoặc hủy đơn và hoàn tiền đầy đủ.

4. Giá bán, hóa đơn và khuyến mãi
- Toàn bộ giá món hiển thị trên website được niêm yết bằng Việt Nam Đồng (VNĐ) tại thời điểm đặt hàng.
- Phí giao hàng (nếu có) được tính tách riêng theo khoảng cách thực tế hoặc thỏa thuận theo từng khu vực phục vụ.
- Các chương trình ưu đãi, combo hoặc món nổi bật có thể thay đổi theo ngày hoặc theo từng cơ sở mà không cần báo trước đối với các đơn chưa xác nhận.

5. Quyền và trách nhiệm của hai bên
- Bếp Thầy Mao cam kết sử dụng nguyên liệu tươi sạch, chế biến đảm bảo vệ sinh an toàn thực phẩm, đóng gói giữ nhiệt cẩn thận và giao đúng món theo đơn.
- Khách hàng cam kết giữ liên lạc qua số điện thoại đã đăng ký trong khoảng thời gian giao hàng dự kiến và thanh toán đầy đủ các khoản phí phát sinh hợp lệ (nếu có).

6. Thay đổi điều khoản
Bếp Thầy Mao có thể cập nhật nội dung Điều khoản sử dụng để phù hợp với quy trình vận hành và quy định pháp luật hiện hành. Phiên bản mới có hiệu lực ngay khi được đăng tải công khai trên website.
"""),
        (PolicyKind.Privacy, """
1. Mục đích thu thập thông tin cá nhân
Bếp Thầy Mao tôn trọng và cam kết bảo vệ quyền riêng tư của khách hàng. Khi đặt món hoặc tra cứu đơn hàng, hệ thống chỉ thu thập các thông tin tối thiểu cần thiết để phục vụ đơn hàng, bao gồm:
- Họ tên người nhận hàng.
- Số điện thoại liên hệ để xác nhận đơn và gọi giao nhận.
- Địa chỉ giao hàng (văn bản hoặc tọa độ vị trí do khách hàng chọn trên bản đồ).
- Ghi chú món ăn hoặc yêu cầu giao nhận riêng cho đơn hàng.

2. Phạm vi sử dụng thông tin
Thông tin của khách hàng được sử dụng duy nhất cho các mục đích sau:
- Tiếp nhận, chế biến, đóng gói và điều phối giao đơn hàng từ cơ sở phù hợp nhất.
- Liên hệ thông báo khi đơn hàng có thay đổi (hết món, trễ giờ cao điểm, xác minh địa chỉ).
- Hỗ trợ tra cứu trạng thái đơn hàng, đối soát thanh toán, đổi trả hoặc giải quyết khiếu nại.
- Cải thiện chất lượng phục vụ và trải nghiệm đặt món trên website (dưới dạng dữ liệu tổng hợp, không định danh cá nhân).

3. Lưu trữ cục bộ trên trình duyệt (LocalStorage / Cookie)
- Website có thể lưu tạm giỏ hàng, lịch sử mã đơn gần nhất và địa chỉ giao hàng quen thuộc ngay trên trình duyệt của khách hàng để rút ngắn thao tác cho lần đặt sau.
- Khách hàng hoàn toàn có thể xóa các địa chỉ đã lưu hoặc xóa dữ liệu trình duyệt bất cứ lúc nào.

4. Chia sẻ thông tin với bên thứ ba
Bếp Thầy Mao tuyệt đối không bán, trao đổi hoặc cho thuê thông tin cá nhân của khách hàng cho bất kỳ bên thứ ba nào vì mục đích thương mại. Dữ liệu giao nhận chỉ được cung cấp trong phạm vi cần thiết cho:
- Nhân viên giao hàng nội bộ hoặc đối tác vận chuyển thực hiện giao đơn.
- Cơ quan nhà nước có thẩm quyền khi có yêu cầu hợp pháp bằng văn bản theo quy định pháp luật.

5. Thời gian lưu trữ và bảo mật dữ liệu
- Dữ liệu đơn hàng được lưu trữ trên hệ thống bảo mật nhằm phục vụ tra cứu, đối soát kế toán và giải quyết hậu mãi theo quy định.
- Mọi kết nối trao đổi dữ liệu giữa trình duyệt và máy chủ đều được mã hóa qua giao thức HTTPS.

6. Quyền của khách hàng đối với dữ liệu cá nhân
Khách hàng có quyền yêu cầu kiểm tra, đính chính thông tin đơn hàng đang xử lý hoặc đề nghị ẩn/xóa thông tin liên hệ sau khi đơn hàng đã hoàn tất bằng cách liên hệ trực tiếp hotline hoặc email của cơ sở phục vụ.
"""),
        (PolicyKind.Delivery, """
1. Thời gian phục vụ và tiếp nhận đơn
- Bếp Thầy Mao phục vụ theo khung giờ mở cửa niêm yết của từng cơ sở (thông thường từ 06:00 đến 21:30 hằng ngày, bao gồm cả cuối tuần và ngày lễ trừ khi có thông báo nghỉ riêng).
- Đối với các đơn đặt ngoài giờ mở cửa (nếu cơ sở bật chế độ nhận đơn đặt trước), đơn sẽ được chuẩn bị và giao vào khung giờ đầu ngày kế tiếp theo ghi chú của khách hàng.

2. Phạm vi giao hàng và điều phối cơ sở
- Mỗi đơn hàng được chế biến trực tiếp và xuất phát từ cơ sở mà khách hàng đã lựa chọn (hoặc cơ sở gần điểm nhận nhất còn đủ món).
- Bán kính giao hàng tiêu chuẩn được tối ưu để đảm bảo xôi và đồ ăn kèm vẫn giữ được độ nóng, dẻo và giòn của hành phi khi đến tay khách hàng.

3. Thời gian giao hàng dự kiến
- Thời gian chuẩn bị tại bếp: trung bình từ 10 đến 15 phút tùy số lượng suất ăn và khung giờ cao điểm (sáng sớm 07:00–08:30 và buổi trưa 11:30–12:30).
- Thời gian vận chuyển: trung bình từ 15 đến 30 phút tùy khoảng cách và tình hình giao thông thực tế.
- Tổng thời gian dự kiến từ lúc thanh toán thành công đến khi nhận hàng dao động khoảng 25–45 phút. Khách hàng có thể theo dõi từng bước xử lý theo thời gian thực tại trang Tra cứu đơn.

4. Phí giao hàng
- Phí giao hàng không gộp cố định vào giá món ăn nhằm đảm bảo minh bạch, và được thông báo rõ hoặc thanh toán riêng theo biểu phí khu vực khi nhận hàng.
- Với các đơn đặt số lượng lớn cho văn phòng, sự kiện hoặc hội nhóm, vui lòng liên hệ trực tiếp hotline cơ sở trước ít nhất 60 phút để được hỗ trợ điều phối riêng.

5. Quy định kiểm tra khi nhận hàng
- Khách hàng vui lòng kiểm tra nhanh số lượng hộp, tên món và tình trạng niêm phong bao bì ngay khi nhận từ nhân viên giao hàng.
- Trường hợp người nhận không nghe máy sau 3 lần liên hệ hoặc quá 15 phút chờ tại điểm giao, đơn hàng có thể được hoàn về cơ sở; khách hàng vui lòng liên hệ lại hotline để sắp xếp giao lại hoặc xử lý theo quy định.
"""),
        (PolicyKind.Payment, """
1. Các phương thức thanh toán được hỗ trợ
Để quá trình đặt xôi diễn ra nhanh chóng và minh bạch, Bếp Thầy Mao hỗ trợ các hình thức thanh toán sau:
- Chuyển khoản ngân hàng nhanh qua mã QR (VietQR): Hệ thống tự động tạo mã QR chứa sẵn số tiền chính xác và nội dung chuyển khoản gắn với mã đơn hàng.
- Thanh toán tiền mặt khi nhận hàng (tại quầy hoặc tùy theo cấu hình áp dụng của từng cơ sở trong từng giai đoạn).

2. Quy trình thanh toán qua VietQR
- Sau khi xác nhận đặt hàng, màn hình thanh toán hiển thị mã VietQR, số tài khoản, tên chủ tài khoản, số tiền và mã đơn hàng (ví dụ: BTM...).
- Khách hàng mở ứng dụng ngân hàng hoặc ví điện tử hỗ trợ VietQR, quét mã và giữ nguyên nội dung chuyển khoản mặc định để hệ thống tự động đối soát trong vài giây.
- Ngay khi tiền được ghi nhận thành công, trạng thái đơn hàng sẽ tự động chuyển sang Đã thanh toán và gửi thẳng xuống màn hình bếp.

3. Thời hạn giữ đơn chờ thanh toán
- Mỗi đơn hàng thanh toán trực tuyến có thời hạn chờ thanh toán nhất định được đếm ngược trực tiếp trên màn hình đơn hàng.
- Nếu quá thời hạn này mà hệ thống chưa nhận được giao dịch, đơn hàng sẽ tự động chuyển sang trạng thái Đã hủy để giải phóng suất món cho khách hàng khác.

4. Xử lý sự cố chuyển khoản (thanh toán trễ, sai nội dung hoặc chuyển dư)
- Trường hợp khách hàng chuyển khoản sau khi đơn đã hết hạn giữ chỗ hoặc vô tình sửa nội dung chuyển khoản khiến hệ thống không tự khớp lệnh, vui lòng giữ lại biên lai giao dịch và liên hệ ngay hotline cơ sở kèm mã đơn hàng.
- Nếu món còn đủ tại cơ sở, nhân viên sẽ xác nhận thủ công để bếp chế biến ngay; nếu hết món hoặc khách không còn nhu cầu, Bếp Thầy Mao sẽ hoàn trả 100% số tiền đã nhận qua tài khoản ngân hàng của khách hàng.
"""),
        (PolicyKind.Refund, """
1. Điều kiện áp dụng đổi món hoặc hoàn tiền
Bếp Thầy Mao cam kết chịu trách nhiệm hoàn toàn và hỗ trợ đổi món mới hoặc hoàn tiền 100% giá trị phần món bị ảnh hưởng trong các trường hợp sau:
- Giao sai món, thiếu món hoặc thiếu đồ ăn kèm (topping) so với đơn hàng đã thanh toán.
- Món ăn có dấu hiệu hư hỏng, biến chất, nguội lạnh bất thường do lỗi đóng gói hoặc vận chuyển kéo dài từ phía bếp.
- Cơ sở hết nguyên liệu đột xuất sau khi khách đã thanh toán thành công và không có món thay thế phù hợp theo mong muốn của khách hàng.
- Khách hàng chuyển khoản trùng hai lần cho cùng một mã đơn hàng hoặc chuyển thừa số tiền.

2. Thời hạn tiếp nhận yêu cầu
- Đối với các vấn đề về sai món, thiếu món hoặc chất lượng món ăn: khách hàng vui lòng phản hồi trong vòng 30 phút kể từ thời điểm nhận hàng.
- Đối với các vấn đề về thanh toán nhầm, chuyển trùng hoặc hủy đơn trước khi bếp chế biến: tiếp nhận ngay trong ngày phát sinh giao dịch.

3. Quy trình kiểm tra và xử lý
- Bước 1: Khách hàng liên hệ trực tiếp số hotline của cơ sở phục vụ (hiển thị trên trang chi tiết đơn hàng) hoặc gửi tin nhắn kèm mã đơn hàng và hình ảnh thực tế món ăn (nếu có).
- Bước 2: Quản lý cơ sở kiểm tra đối chiếu với bill bếp và xác nhận phương án xử lý trong vòng 10–15 phút.
- Bước 3: Thực hiện giao bù/đổi món nóng mới ngay lập tức (miễn phí vận chuyển phát sinh) hoặc hoàn tiền về tài khoản khách hàng.

4. Thời gian hoàn tiền
- Hoàn tiền qua chuyển khoản ngân hàng được thực hiện ngay trong ngày (thường từ 1 đến 4 giờ làm việc sau khi xác nhận thông tin tài khoản nhận hoàn).
- Trường hợp hủy đơn chủ động: khách hàng chỉ có thể hủy đơn khi đơn chưa được bếp nhận chế biến (trạng thái Chờ thanh toán hoặc trước bước Bếp đang làm).
"""),
        (PolicyKind.Complaint, """
1. Kênh tiếp nhận góp ý và khiếu nại
Bếp Thầy Mao luôn trân trọng mọi phản hồi của khách hàng để hoàn thiện từng suất xôi và dịch vụ mỗi ngày. Khách hàng có thể gửi khiếu nại hoặc góp ý qua các kênh chính thức sau:
- Hotline trực tiếp của từng cơ sở (hiển thị ở chân trang website, trang Các cơ sở và trên phiếu theo dõi đơn hàng).
- Email chăm sóc khách hàng được công bố tại mục Thông tin người bán ở chân trang.
- Trao đổi trực tiếp với quản lý ca tại quầy đối với khách hàng mua mang về.

2. Các vấn đề được tiếp nhận giải quyết
- Chất lượng món ăn, khẩu vị, định lượng suất ăn và vấn đề vệ sinh an toàn thực phẩm.
- Thái độ phục vụ của nhân viên bếp, nhân viên thu ngân hoặc nhân viên giao nhận.
- Sai sót trong quá trình thanh toán, xuất đơn, giao trễ quá thời gian cam kết hoặc sai thông tin đơn hàng.

3. Quy trình và thời hạn giải quyết khiếu nại
- Tiếp nhận & ghi nhận: Ngay khi nhận được phản ánh, nhân viên trực hotline ghi nhận mã đơn hàng, cơ sở phục vụ, thời điểm phát sinh và nội dung chi tiết.
- Xác minh nội bộ: Quản lý cơ sở kiểm tra lại camera khu vực đóng gói, nhật ký trạng thái đơn hàng trên hệ thống và làm việc với nhân sự liên quan trong vòng 30 phút.
- Phản hồi & khắc phục: Bếp Thầy Mao cam kết phản hồi phương án giải quyết rõ ràng cho khách hàng trong ngày (tối đa không quá 24 giờ kể từ lúc tiếp nhận đối với các trường hợp cần đối soát ngân hàng).

4. Nguyên tắc xử lý công bằng và cầu thị
Mọi khiếu nại hợp lệ đều được xử lý trên tinh thần bảo vệ tối đa quyền lợi của người tiêu dùng, minh bạch, tôn trọng và không né tránh trách nhiệm. Trường hợp hai bên chưa đạt được sự thống nhất qua trao đổi trực tiếp, các bên ưu tiên thương lượng hòa giải trên cơ sở tuân thủ pháp luật Việt Nam hiện hành.
"""),
    ];

    public async Task<int> SeedPoliciesAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        Dictionary<PolicyKind, ShopPolicy> existing = await db.ShopPolicies
            .Where(policy => policy.OwnerId == ownerId)
            .ToDictionaryAsync(policy => policy.Kind, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();
        int changed = 0;
        foreach ((PolicyKind kind, string body) in _samplePolicies)
        {
            if (existing.TryGetValue(kind, out ShopPolicy? current))
            {
                if (string.IsNullOrWhiteSpace(current.Body) || _legacyShortBodies.Contains(current.Body))
                {
                    current.Set(body, now);
                    changed++;
                }
                continue;
            }
            db.ShopPolicies.Add(ShopPolicy.Create(ownerId, kind, body, now));
            changed++;
        }
        if (changed > 0) await db.SaveChangesAsync(cancellationToken);
        return changed;
    }
}
