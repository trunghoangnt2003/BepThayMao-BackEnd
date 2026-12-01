using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Integration.Tests.Infrastructure;

namespace Bepthaymao.Integration.Tests.Auth;

/// <summary>Xóa mềm danh mục, vai trò, tài khoản: chặn khi còn dữ liệu dùng, không bị seed tạo lại, phiên bị thu hồi.</summary>
public sealed class SoftDeleteTests(InfrastructureFixture infrastructure) : IClassFixture<InfrastructureFixture>
{
    private const string _password = "mat-khau-nhan-vien-12";
    private static readonly string[] _ordersRead = ["orders.read"];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CategoryWithDishesIsKeptEmptyOneIsDeletedAndNotRecreatedAddonCannotBeDeleted()
    {
        await using AuthWorld world = await AuthWorld.CreateAsync(infrastructure);
        HttpClient owner = await world.ClientForAsync(AuthSubject.Owner1);
        JsonElement[] categories = await ArrayAsync(owner, "/api/v1/owner/menu/categories");
        Guid chay = Id(categories, c => c.GetProperty("name").GetString() == "Chay");
        Guid addon = Id(categories, c => c.GetProperty("isAddon").GetBoolean());

        using HttpResponseMessage dish = await owner.PostAsJsonAsync("/api/v1/owner/dishes",
            new { name = "Xôi chay", price = 30000, category = "Chay", categoryId = chay, isFeatured = false, sortOrder = 0 }, Token);
        Assert.Equal(HttpStatusCode.Created, dish.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/v1/owner/menu/categories/{chay}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.DeleteAsync($"/api/v1/owner/menu/categories/{addon}", Token)).StatusCode);

        Guid ngot = Id(categories, c => c.GetProperty("name").GetString() == "Xôi ngọt");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/owner/menu/categories/{ngot}", Token)).StatusCode);
        JsonElement[] after = await ArrayAsync(owner, "/api/v1/owner/menu/categories");
        Assert.DoesNotContain(after, c => c.GetProperty("name").GetString() == "Xôi ngọt");

        using HttpResponseMessage again = await owner.PostAsJsonAsync("/api/v1/owner/menu/categories",
            new { name = "Xôi ngọt", sortOrder = 5, isActive = true }, Token);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);

        HttpClient other = await world.ClientForAsync(AuthSubject.Owner2);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/v1/owner/menu/categories/{chay}", Token)).StatusCode);
    }

    [Fact]
    public async Task RoleInUseIsKeptUnusedRoleIsDeletedAndAdminIsProtected()
    {
        await using AuthWorld world = await AuthWorld.CreateAsync(infrastructure);
        HttpClient owner = await world.ClientForAsync(AuthSubject.Owner1);
        Guid used = await IdOf(await owner.PostAsJsonAsync("/api/v1/owner/roles", new { name = "Thu ngân", permissions = _ordersRead }, Token));
        Guid unused = await IdOf(await owner.PostAsJsonAsync("/api/v1/owner/roles", new { name = "Bếp", permissions = _ordersRead }, Token));
        await CreateStaffAsync(owner, world, "thu-ngan", used);

        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/v1/owner/roles/{used}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.DeleteAsync($"/api/v1/owner/roles/{Guid.Empty}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/owner/roles/{unused}", Token)).StatusCode);
        JsonElement[] roles = await ArrayAsync(owner, "/api/v1/owner/roles");
        Assert.DoesNotContain(roles, r => r.GetProperty("id").GetGuid() == unused);
        Assert.Contains(roles, r => r.GetProperty("id").GetGuid() == used);
    }

    [Fact]
    public async Task DeletedAccountLosesSessionDisappearsAndFreesItsIdentifierButOwnerCannotDeleteSelf()
    {
        await using AuthWorld world = await AuthWorld.CreateAsync(infrastructure);
        HttpClient owner = await world.ClientForAsync(AuthSubject.Owner1);
        Guid role = await IdOf(await owner.PostAsJsonAsync("/api/v1/owner/roles", new { name = "Thu ngân", permissions = _ordersRead }, Token));
        Guid staffId = await CreateStaffAsync(owner, world, "nhan-vien-1", role);
        HttpClient staff = world.Factory.CreateClient();
        await LoginAsync(staff, "nhan-vien-1");

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/owner/staff/{staffId}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.GetAsync("/api/v1/me/access", Token)).StatusCode);
        Assert.DoesNotContain(await ArrayAsync(owner, "/api/v1/owner/staff"), a => a.GetProperty("id").GetGuid() == staffId);
        using HttpResponseMessage login = await world.Factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login",
            new { identifier = "nhan-vien-1", password = _password }, Token);
        Assert.NotEqual(HttpStatusCode.OK, login.StatusCode);

        await CreateStaffAsync(owner, world, "nhan-vien-1", role);

        JsonElement[] accounts = await ArrayAsync(owner, "/api/v1/owner/staff");
        Guid self = Id(accounts, a => a.GetProperty("isAdmin").GetBoolean());
        Assert.NotEqual(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/owner/staff/{self}", Token)).StatusCode);
    }

    private static async Task<Guid> CreateStaffAsync(HttpClient owner, AuthWorld world, string identifier, Guid roleId) =>
        await IdOf(await owner.PostAsJsonAsync("/api/v1/owner/staff", new
        {
            identifier,
            displayName = "Nhân viên",
            password = _password,
            roleId,
            branchIds = new[] { world.BranchA1 },
        }, Token));

    private static async Task LoginAsync(HttpClient client, string identifier)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync("/api/v1/auth/login", new { identifier, password = _password }, Token);
        response.EnsureSuccessStatusCode();
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        client.DefaultRequestHeaders.Authorization = new("Bearer", json.RootElement.GetProperty("accessToken").GetString());
    }

    private static async Task<Guid> IdOf(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
            return json.RootElement.GetProperty("id").GetGuid();
        }
    }

    private static async Task<JsonElement[]> ArrayAsync(HttpClient client, string path)
    {
        using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync(path, Token));
        return [.. json.RootElement.EnumerateArray().Select(element => element.Clone())];
    }

    private static Guid Id(JsonElement[] items, Func<JsonElement, bool> match) => items.First(match).GetProperty("id").GetGuid();
}
