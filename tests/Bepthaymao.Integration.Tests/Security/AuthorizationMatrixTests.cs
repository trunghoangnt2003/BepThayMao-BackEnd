using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bepthaymao.Api.Security;
using Bepthaymao.Domain.Menu;
using Bepthaymao.Domain.Shop;
using Bepthaymao.Infrastructure.Persistence;
using Bepthaymao.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bepthaymao.Integration.Tests.Security;

/// <summary>Một DB, một bộ client đã đăng nhập cho cả lớp: ma trận có nhiều chục ô nên không dựng lại thế giới mỗi ô.</summary>
public sealed class MatrixWorldFixture : IAsyncLifetime
{
    private readonly InfrastructureFixture _infrastructure = new();
    private readonly Dictionary<string, HttpClient> _clients = [];

    internal AuthWorld World { get; private set; } = null!;
    internal Guid Owner1Dish { get; private set; }
    internal Guid Owner2Dish { get; private set; }
    internal Guid Owner1Banner { get; private set; }

    public HttpClient ClientFor(string subject) => _clients[subject];

    public async ValueTask InitializeAsync()
    {
        await _infrastructure.InitializeAsync();
        World = await AuthWorld.CreateAsync(_infrastructure);
        Owner1Dish = await CreateDishAsync(World.Owner1Id);
        Owner2Dish = await CreateDishAsync(World.Owner2Id);
        Owner1Banner = await CreateBannerAsync(World.Owner1Id);
        foreach (AuthSubject subject in Enum.GetValues<AuthSubject>())
            _clients[subject.ToString()] = await World.ClientForAsync(subject);
    }

    /// <summary>Tạo món mới của Owner (DELETE cần tài nguyên riêng mỗi lần gọi vì xóa mềm không lặp lại được).</summary>
    internal async Task<Guid> CreateDishAsync(Guid ownerId)
    {
        using IServiceScope scope = World.Factory.Services.CreateSystemScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Dish dish = Dish.Create(Guid.CreateVersion7(), ownerId, new("Món ma trận", null, 10000, null, DishCategory.XoiMan, false, 0), DateTimeOffset.UtcNow);
        db.Dishes.Add(dish);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return dish.Id;
    }

    internal async Task<Guid> CreateBannerAsync(Guid ownerId)
    {
        using IServiceScope scope = World.Factory.Services.CreateSystemScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        ShopBanner banner = ShopBanner.Create(Guid.CreateVersion7(), ownerId, new("Banner ma trận", null, null, null, 0, true), DateTimeOffset.UtcNow);
        db.ShopBanners.Add(banner);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return banner.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await World.DisposeAsync();
        await _infrastructure.DisposeAsync();
    }
}

/// <summary>
/// SC-006: ma trận endpoint × chủ thể. Bảng endpoint là nguồn kỳ vọng; test đối chiếu nó với EndpointDataSource
/// nên thêm endpoint được bảo vệ mà quên ma trận thì đỏ.
/// </summary>
public sealed partial class AuthorizationMatrixTests(MatrixWorldFixture fixture) : IClassFixture<MatrixWorldFixture>
{
    private sealed record Endpoint(string Method, string Template, bool OwnerArea, bool PerBranch, int SuccessStatus, bool Owner1Resource = false, bool AnyStaff = false)
    {
        public string Key => $"{Method} {Template}";
    }

    private static readonly Endpoint[] _endpoints =
    [
        new("GET", "/owner/payments", true, false, 200),
        new("GET", "/manager/payments", false, false, 200),
        // Resource absent here; real Owner confirmation and cross-owner scope are covered by SePayWebhookTests.
        new("POST", "/owner/orders/{orderId}/confirm-payment", true, false, 404),
        new("GET", "/owner/branches", true, false, 200),
        new("POST", "/owner/branches", true, false, 201),
        new("GET", "/owner/branches/{branchId}", true, true, 200),
        new("PUT", "/owner/branches/{branchId}", true, true, 200),
        new("POST", "/owner/branches/{branchId}/manager/reset-password", true, true, 204),
        new("GET", "/manager/branch/settings", false, false, 200),
        new("PUT", "/manager/branch/settings", false, false, 200),
        new("GET", "/owner/dishes", true, false, 200),
        new("POST", "/owner/dishes", true, false, 201),
        new("PUT", "/owner/dishes/{dishId}", true, false, 200, Owner1Resource: true),
        new("DELETE", "/owner/dishes/{dishId}", true, false, 204, Owner1Resource: true),
        new("POST", "/owner/media/uploads", true, false, 200),
        new("GET", "/owner/branches/{branchId}/dishes", true, true, 200),
        new("PUT", "/owner/branches/{branchId}/dishes/{dishId}/availability", true, true, 200),
        new("POST", "/owner/branches/{branchId}/dishes/availability", true, true, 200),
        new("GET", "/owner/shop-content/banners", true, false, 200),
        new("POST", "/owner/shop-content/banners", true, false, 201),
        new("PUT", "/owner/shop-content/banners/{bannerId}", true, false, 200, Owner1Resource: true),
        new("DELETE", "/owner/shop-content/banners/{bannerId}", true, false, 204, Owner1Resource: true),
        new("PUT", "/owner/shop-content/about", true, false, 200),
        new("GET", "/owner/shop-content/legal", true, false, 200),
        new("PUT", "/owner/shop-content/legal", true, false, 200),
        new("PUT", "/owner/shop-content/policies/{kind}", true, false, 200),
        new("GET", "/owner/orders", true, false, 200),
        new("POST", "/owner/orders/{orderId}/status", true, false, 404),
        new("GET", "/manager/dishes", false, false, 200),
        new("PUT", "/manager/dishes/{dishId}/availability", false, false, 200),
        new("POST", "/manager/dishes/availability", false, false, 200),
        new("GET", "/manager/orders", false, false, 200),
        new("POST", "/manager/orders/{orderId}/status", false, false, 404),
        new("PUT", "/owner/orders/{orderId}/internal-note", true, false, 404),
        new("PUT", "/manager/orders/{orderId}/internal-note", false, false, 404),
        new("GET", "/owner/branches/{branchId}/printer", true, true, 200),
        new("PUT", "/owner/branches/{branchId}/printer", true, true, 200),
        new("POST", "/owner/branches/{branchId}/printer/key", true, true, 200),
        new("POST", "/owner/branches/{branchId}/printer/test", true, true, 409),
        new("GET", "/owner/branches/{branchId}/printer/preview", true, true, 200),
        new("GET", "/owner/printing/bridge", true, false, 404),
        new("POST", "/owner/orders/{orderId}/print", true, false, 404),
        new("POST", "/manager/orders/{orderId}/print", false, false, 404),
        new("GET", "/owner/orders/{orderId}/receipt-lookup", true, false, 404),
        new("GET", "/manager/orders/{orderId}/receipt-lookup", false, false, 404),
        new("GET", "/owner/overview", true, false, 200),
        new("GET", "/manager/overview", false, false, 200),
        new("GET", "/owner/notifications", true, false, 200),
        new("GET", "/manager/notifications", false, false, 200),
        new("GET", "/owner/telegram/connections", true, false, 200),
        new("GET", "/owner/telegram/discovered-chats", true, false, 200),
        new("GET", "/owner/telegram/users", true, false, 200),
        new("DELETE", "/owner/telegram/users/{userId}", true, false, 404),
        // Group chưa được bot nhận diện nên Owner đúng cơ sở nhận 400, không phải 200 (không ghi dữ liệu mẫu).
        new("PUT", "/owner/branches/{branchId}/telegram", true, true, 400),
        new("DELETE", "/owner/branches/{branchId}/telegram", true, true, 204),
        new("POST", "/owner/branches/{branchId}/telegram/test", true, true, 409),
        new("POST", "/me/telegram/link-code", false, false, 200, AnyStaff: true),
        new("GET", "/me/telegram/link", false, false, 200, AnyStaff: true),
        new("DELETE", "/me/telegram/link", false, false, 204, AnyStaff: true),
        new("GET", "/me/access", false, false, 200, AnyStaff: true),
        // 400 = qua xác thực và phân quyền, dừng ở mật khẩu hiện tại sai; 204 sẽ thu hồi JWT dùng chung của ma trận.
        new("POST", "/me/password", false, false, 400, AnyStaff: true),
        new("GET", "/owner/permissions", true, false, 200),
        new("GET", "/owner/roles", true, false, 200),
        new("POST", "/owner/roles", true, false, 201),
        new("PUT", "/owner/roles/{roleId}", true, false, 404),
        new("GET", "/owner/staff", true, false, 200),
        // Danh sách cơ sở rỗng: Owner nhận 400 hợp lệ hoá, không tạo tài khoản thật; quản lý vẫn bị chặn 403 trước đó.
        new("POST", "/owner/staff", true, false, 400),
        new("PUT", "/owner/staff/{userId}", true, false, 400),
        new("POST", "/owner/staff/{userId}/reset-password", true, false, 404),
        new("GET", "/owner/menu/categories", true, false, 200),
        new("POST", "/owner/menu/categories", true, false, 201),
        new("PUT", "/owner/menu/categories/{categoryId}", true, false, 404),
        // Xóa mềm: tài nguyên không có ở đây nên Owner nhận 404, quản lý vẫn bị chặn 403 trước đó.
        new("DELETE", "/owner/menu/categories/{categoryId}", true, false, 404),
        new("DELETE", "/owner/roles/{roleId}", true, false, 404),
        new("DELETE", "/owner/staff/{userId}", true, false, 404),
        // Danh sách admin chuẩn (ADR-0023): /page và /export cùng quyền với danh sách gốc.
        new("GET", "/owner/branches/page", true, false, 200),
        new("GET", "/owner/branches/export", true, false, 200),
        new("GET", "/owner/menu/categories/page", true, false, 200),
        new("GET", "/owner/menu/categories/export", true, false, 200),
        new("POST", "/owner/menu/categories/reorder", true, false, 204),
        new("GET", "/owner/dishes/page", true, false, 200),
        new("GET", "/owner/dishes/export", true, false, 200),
        new("POST", "/owner/dishes/reorder", true, false, 204),
        new("GET", "/owner/shop-content/banners/page", true, false, 200),
        new("GET", "/owner/shop-content/banners/export", true, false, 200),
        new("GET", "/owner/branches/{branchId}/dishes/page", true, true, 200),
        new("GET", "/owner/branches/{branchId}/dishes/export", true, true, 200),
        new("GET", "/owner/staff/page", true, false, 200),
        new("GET", "/owner/staff/export", true, false, 200),
        new("GET", "/owner/roles/page", true, false, 200),
        new("GET", "/owner/roles/export", true, false, 200),
        new("GET", "/owner/telegram/connections/page", true, false, 200),
        new("GET", "/owner/telegram/connections/export", true, false, 200),
        new("GET", "/owner/orders/page", true, false, 200),
        new("GET", "/owner/orders/export", true, false, 200),
        new("GET", "/manager/orders/page", false, false, 200),
        new("GET", "/manager/orders/export", false, false, 200),
        new("GET", "/manager/dishes/page", false, false, 200),
        new("GET", "/manager/dishes/export", false, false, 200),
    ];

    private static readonly string[] _subjects = ["Anonymous", "Owner1", "Owner2", "ManagerA1", "ManagerA2", "ManagerB1"];
    private static readonly string[] _branches = ["A1", "A2", "B1"];

    // Chủ sở hữu thật của từng cơ sở: Owner1 giữ A1 và A2, Owner2 giữ B1.
    private static readonly Dictionary<string, string> _ownerOfBranch = new() { ["A1"] = "Owner1", ["A2"] = "Owner1", ["B1"] = "Owner2" };

    private static int _createdManagers;
    // Guid.Empty là vai trò Admin được bảo vệ (403); dùng ID không tồn tại để kiểm đường 404.
    private static readonly Guid _missingRole = Guid.CreateVersion7();

    private static int Expected(Endpoint endpoint, string subject, string branch)
    {
        if (subject == "Anonymous") return 401;
        if (!endpoint.AnyStaff && endpoint.OwnerArea != subject.StartsWith("Owner", StringComparison.Ordinal)) return 403;
        // Món/banner thuộc Owner1: Owner2 nhận 404 (không lộ sự tồn tại).
        if (endpoint.Owner1Resource) return subject == "Owner1" ? endpoint.SuccessStatus : 404;
        if (!endpoint.PerBranch) return endpoint.SuccessStatus;
        return _ownerOfBranch[branch] == subject ? endpoint.SuccessStatus : 404;
    }

    private static IEnumerable<(string Endpoint, string Subject, string Branch, int Expected)> AllCells() =>
        from endpoint in _endpoints
        from subject in _subjects
        from branch in endpoint.PerBranch ? _branches : [""]
        select (endpoint.Key, subject, branch, Expected(endpoint, subject, branch));

    public static TheoryData<string, string, string, int> Cells()
    {
        TheoryData<string, string, string, int> cells = [];
        foreach ((string endpoint, string subject, string branch, int expected) in AllCells())
            cells.Add(endpoint, subject, branch, expected);
        return cells;
    }

    public static TheoryData<string, string, string, int> SuccessfulCells()
    {
        TheoryData<string, string, string, int> cells = [];
        foreach ((string endpoint, string subject, string branch, int expected) in AllCells().Where(cell => cell.Expected is >= 200 and < 300))
            cells.Add(endpoint, subject, branch, expected);
        return cells;
    }

    private Guid IdOf(string branch) => branch switch
    {
        "A1" => fixture.World.BranchA1,
        "A2" => fixture.World.BranchA2,
        "B1" => fixture.World.BranchB1,
        _ => Guid.Empty,
    };

    private static string NameOf(string branch) => $"Cơ sở {branch}";

    /// <summary>Món dùng cho ô ma trận: món của Owner1, hoặc món của chủ cơ sở (theo route hoặc theo cơ sở của quản lý).</summary>
    private async Task<Guid> DishFor(Endpoint endpoint, string subject, string branch)
    {
        if (endpoint.Owner1Resource) return endpoint.Method == "DELETE" ? await fixture.CreateDishAsync(fixture.World.Owner1Id) : fixture.Owner1Dish;
        string ownerBranch = endpoint.PerBranch ? branch : subject switch { "ManagerB1" => "B1", _ => "A1" };
        return _ownerOfBranch[ownerBranch] == "Owner2" ? fixture.Owner2Dish : fixture.Owner1Dish;
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string endpointKey, string subject, string branch)
    {
        Endpoint endpoint = _endpoints.Single(value => value.Key == endpointKey);
        string path = "/api/v1" + endpoint.Template.Replace("{orderId}", Guid.Empty.ToString(), StringComparison.Ordinal).Replace("{branchId}", IdOf(branch).ToString(), StringComparison.Ordinal);
        if (path.Contains("{dishId}", StringComparison.Ordinal))
            path = path.Replace("{dishId}", (await DishFor(endpoint, subject, branch)).ToString(), StringComparison.Ordinal);
        path = path.Replace("{kind}", "privacy", StringComparison.Ordinal).Replace("{userId}", Guid.Empty.ToString(), StringComparison.Ordinal)
            .Replace("{roleId}", _missingRole.ToString(), StringComparison.Ordinal).Replace("{categoryId}", Guid.Empty.ToString(), StringComparison.Ordinal);
        if (path.Contains("{bannerId}", StringComparison.Ordinal))
            path = path.Replace("{bannerId}", (endpoint.Method == "DELETE" ? await fixture.CreateBannerAsync(fixture.World.Owner1Id) : fixture.Owner1Banner).ToString(), StringComparison.Ordinal);
        using HttpRequestMessage request = new(new HttpMethod(endpoint.Method), path);
        if (endpoint.Method != "GET") request.Content = JsonContent.Create(BodyFor(endpoint, branch));
        using HttpResponseMessage response = await fixture.ClientFor(subject).SendAsync(request, TestContext.Current.CancellationToken);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // Thân luôn hợp lệ và không đổi dữ liệu mẫu: một ô lệch quyền không được phép trả 400 che lỗi phân quyền.
    private static JsonObject BodyFor(Endpoint endpoint, string branch) => endpoint.Key switch
    {
        "POST /owner/orders/{orderId}/confirm-payment" => new JsonObject(),
        "POST /owner/media/uploads" => new JsonObject { ["contentType"] = "image/png" },
        "PUT /owner/orders/{orderId}/internal-note" or "PUT /manager/orders/{orderId}/internal-note" => new JsonObject { ["internalNote"] = "Ghi chú ma trận" },
        "PUT /owner/branches/{branchId}/printer" => new JsonObject { ["mode"] = "Browser", ["width"] = 80, ["copy"] = "Both", ["printOnPayment"] = false },
        "POST /owner/orders/{orderId}/print" or "POST /manager/orders/{orderId}/print" => new JsonObject { ["copy"] = "Kitchen" },
        "POST /manager/orders/{orderId}/status" or "POST /owner/orders/{orderId}/status" => new JsonObject { ["to"] = "Accepted" },
        "POST /owner/branches" => new JsonObject
        {
            ["branch"] = OwnerSettings("Cơ sở mới"),
            ["manager"] = new JsonObject { ["identifier"] = $"quan-ly-ma-tran-{Interlocked.Increment(ref _createdManagers)}", ["password"] = "mat-khau-quan-ly-12" },
        },
        "PUT /owner/branches/{branchId}" => OwnerSettings(NameOf(branch)),
        "PUT /owner/branches/{branchId}/telegram" => new JsonObject { ["chatId"] = -999 },
        "POST /owner/branches/{branchId}/manager/reset-password" => new JsonObject { ["newPassword"] = "mat-khau-moi-ma-tran-12" },
        "POST /owner/dishes" or "PUT /owner/dishes/{dishId}" => new JsonObject { ["name"] = "Món ma trận", ["price"] = 10000, ["category"] = "XoiMan" },
        "POST /owner/dishes/reorder" or "POST /owner/menu/categories/reorder" => new JsonObject { ["orderedIds"] = new JsonArray() },
        "PUT /owner/branches/{branchId}/dishes/{dishId}/availability" or "PUT /manager/dishes/{dishId}/availability"
            or "POST /owner/branches/{branchId}/dishes/availability" or "POST /manager/dishes/availability" => new JsonObject { ["isAvailable"] = true },
        "POST /owner/shop-content/banners" or "PUT /owner/shop-content/banners/{bannerId}" => new JsonObject { ["title"] = "Banner ma trận", ["sortOrder"] = 0, ["isActive"] = true },
        "PUT /owner/shop-content/about" => new JsonObject { ["about"] = "Giới thiệu ma trận" },
        "PUT /owner/shop-content/legal" => new JsonObject { ["businessName"] = "Hộ kinh doanh ma trận" },
        "PUT /owner/shop-content/policies/{kind}" => new JsonObject { ["body"] = "Chính sách ma trận" },
        "POST /owner/roles" or "PUT /owner/roles/{roleId}" => new JsonObject
        {
            ["name"] = $"Vai trò ma trận {Interlocked.Increment(ref _createdManagers)}",
            ["permissions"] = new JsonArray("orders.read"),
        },
        // Vai trò không tồn tại: Owner nhận 404 mà không tạo tài khoản thật trong dữ liệu mẫu.
        "POST /owner/staff" => new JsonObject
        {
            ["identifier"] = $"nhan-vien-ma-tran-{Interlocked.Increment(ref _createdManagers)}",
            ["displayName"] = "Nhân viên ma trận",
            ["password"] = "mat-khau-nhan-vien-12",
            ["roleId"] = Guid.Empty,
            ["branchIds"] = new JsonArray(),
        },
        "PUT /owner/staff/{userId}" => new JsonObject
        {
            ["displayName"] = "Nhân viên ma trận",
            ["roleId"] = Guid.Empty,
            ["branchIds"] = new JsonArray(),
            ["isActive"] = true,
        },
        "POST /owner/staff/{userId}/reset-password" => new JsonObject { ["password"] = "mat-khau-moi-ma-tran-12" },
        "POST /me/password" => new JsonObject { ["currentPassword"] = "khong-phai-mat-khau-12", ["newPassword"] = "mat-khau-moi-ma-tran-12" },
        "POST /owner/menu/categories" or "PUT /owner/menu/categories/{categoryId}" => new JsonObject
        {
            ["name"] = $"Danh mục ma trận {Interlocked.Increment(ref _createdManagers)}",
            ["sortOrder"] = 10,
            ["isActive"] = true,
        },
        _ => new JsonObject
        {
            ["phone"] = "0901234567",
            ["openTime"] = "06:00",
            ["closeTime"] = "21:30",
            ["abandonedThresholdMinutes"] = 10,
        },
    };

    private static JsonObject OwnerSettings(string name) => new()
    {
        ["name"] = name,
        ["address"] = "1 Đường Thử, Quận 1",
        ["phone"] = "0901234567",
        ["lat"] = 10.77,
        ["lng"] = 106.7,
        ["openTime"] = "06:00",
        ["closeTime"] = "21:30",
        ["abandonedThresholdMinutes"] = 10,
        ["isActive"] = true,
    };

    [GeneratedRegex(@"\{(\w+):[^}]+\}", RegexOptions.CultureInvariant)]
    private static partial Regex RouteConstraint();

    private static string Normalize(string rawPattern)
    {
        string path = rawPattern.Replace("/api/v{version:apiVersion}", "", StringComparison.Ordinal);
        path = RouteConstraint().Replace(path, "{$1}");
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    [Fact]
    public void EveryProtectedEndpointIsInMatrix()
    {
        EndpointDataSource source = fixture.World.Factory.Services.GetRequiredService<EndpointDataSource>();
        string[] protectedEndpoints = [.. source.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null
                && !endpoint.RoutePattern.RawText!.StartsWith("/api/hubs/", StringComparison.Ordinal))
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["?"])
                .Select(method => $"{method} {Normalize(endpoint.RoutePattern.RawText!)}"))
            .Order(StringComparer.Ordinal)];
        Assert.Equal(_endpoints.Select(endpoint => endpoint.Key).Order(StringComparer.Ordinal), protectedEndpoints);
    }

    [Fact]
    public void MatrixCoversEverySubjectOnEveryEndpoint()
    {
        Assert.Equal(_endpoints.Sum(endpoint => _subjects.Length * (endpoint.PerBranch ? _branches.Length : 1)), AllCells().Count());
        Assert.True(AllCells().Count() > 50);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public async Task Matrix(string endpointKey, string subject, string branch, int expected)
    {
        (HttpStatusCode status, string body) = await SendAsync(endpointKey, subject, branch);
        Assert.True((int)status == expected, $"{subject} {endpointKey} (cơ sở '{branch}'): mong {expected}, nhận {(int)status}: {body}");
    }

    [Theory]
    [MemberData(nameof(SuccessfulCells))]
    public async Task NoCrossBranchDataInSuccessfulResponses(string endpointKey, string subject, string branch, int expected)
    {
        (HttpStatusCode status, string body) = await SendAsync(endpointKey, subject, branch);
        Assert.True((int)status == expected, $"{subject} {endpointKey} (cơ sở '{branch}'): mong {expected}, nhận {(int)status}: {body}");
        string[] visible = subject switch
        {
            "Owner1" => ["A1", "A2"],
            "Owner2" => ["B1"],
            "ManagerA1" => ["A1"],
            "ManagerA2" => ["A2"],
            _ => ["B1"],
        };
        foreach (string foreign in _branches.Except(visible))
        {
            Assert.DoesNotContain(IdOf(foreign).ToString(), body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(NameOf(foreign), body, StringComparison.Ordinal);
        }
        foreach (Guid foreignOwner in new[] { fixture.World.Owner1Id, fixture.World.Owner2Id })
            Assert.DoesNotContain(foreignOwner.ToString(), body, StringComparison.OrdinalIgnoreCase);
        if (endpointKey is "GET /manager/branch/settings" or "PUT /manager/branch/settings")
            Assert.Contains(NameOf(visible[0]), body, StringComparison.Ordinal);
    }
}
