using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Bepthaymao.Integration.Tests.Auth;

/// <summary>Vai trò tuỳ chỉnh: đăng nhập được, quyền và phạm vi cơ sở do server quyết, thu hồi có hiệu lực ngay.</summary>
public sealed class StaffAccessTests(InfrastructureFixture infrastructure) : IClassFixture<InfrastructureFixture>
{
    private const string _staffPassword = "mat-khau-thu-ngan-12";
    private static readonly string[] _cashier = ["orders.read"];

    [Fact]
    public async Task CustomRoleStaffIsLimitedToPermissionsAndAssignedBranchAndLosesSessionWhenLocked()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using AuthWorld world = await AuthWorld.CreateAsync(infrastructure);
        HttpClient owner = await world.ClientForAsync(AuthSubject.Owner1);

        Guid roleId = await IdOf(await owner.PostAsJsonAsync("/api/v1/owner/roles",
            new { name = "Thu ngân", permissions = _cashier }, token), HttpStatusCode.Created);
        Guid staffId = await IdOf(await owner.PostAsJsonAsync("/api/v1/owner/staff", new
        {
            identifier = "thu-ngan-a1",
            displayName = "Lan",
            password = _staffPassword,
            roleId,
            branchIds = new[] { world.BranchA1 },
        }, token), HttpStatusCode.Created);

        HttpClient staff = world.Factory.CreateClient();
        await LoginAsync(staff, "thu-ngan-a1");

        using (JsonDocument access = JsonDocument.Parse(await staff.GetStringAsync("/api/v1/me/access", token)))
        {
            Assert.Equal(["orders.read"], access.RootElement.GetProperty("permissions").EnumerateArray().Select(value => value.GetString()));
            Assert.Equal([world.BranchA1], access.RootElement.GetProperty("branches").EnumerateArray().Select(value => value.GetProperty("id").GetGuid()));
            Assert.False(access.RootElement.TryGetProperty("ownerId", out _));
        }

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(staff, "/api/v1/manager/orders", world.BranchA1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(staff, "/api/v1/manager/orders", world.BranchA2)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(staff, "/api/v1/manager/orders", world.BranchB1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(staff, "/api/v1/manager/dishes", world.BranchA1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/v1/owner/orders", token)).StatusCode);

        HttpClient otherOwner = await world.ClientForAsync(AuthSubject.Owner2);
        object locked = new { displayName = "Lan", roleId, branchIds = new[] { world.BranchA1 }, isActive = false };
        Assert.Equal(HttpStatusCode.NotFound, (await otherOwner.PutAsJsonAsync($"/api/v1/owner/staff/{staffId}", locked, token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/owner/staff/{staffId}", locked, token)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.GetAsync("/api/v1/me/access", token)).StatusCode);

        string[] actions = await world.WithDbAsync(db => db.StaffAccessAudits.Where(audit => audit.TargetId == staffId)
            .OrderBy(audit => audit.CreatedAt).Select(audit => audit.Action).ToArrayAsync(token));
        Assert.Equal(["account.create", "account.assign"], actions);
    }

    private static async Task<Guid> IdOf(HttpResponseMessage response, HttpStatusCode expected)
    {
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == expected, $"mong {expected}, nhận {response.StatusCode}: {body}");
        using JsonDocument json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task LoginAsync(HttpClient client, string identifier)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { identifier, password = _staffPassword }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("accessToken").GetString());
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string path, Guid branchId)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Add("X-Branch-Id", branchId.ToString());
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
