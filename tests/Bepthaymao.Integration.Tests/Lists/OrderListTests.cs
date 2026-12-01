using System.Net;
using System.Text.Json;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Integration.Tests.Infrastructure;
using Bepthaymao.Integration.Tests.Payments;
using ClosedXML.Excel;

namespace Bepthaymao.Integration.Tests.Lists;

/// <summary>Đơn hàng: /page cắt trang ở DB kèm tổng, tìm theo mã đơn; /export cùng bộ lọc.</summary>
[Collection(SharedInfrastructure.Name)]
public sealed class OrderListTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private PaymentWorld _world = null!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _world = await PaymentWorld.CreateAsync(infrastructure);
    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    [Fact]
    public async Task OwnerPagesOrdersWithTotalAndSearchesByCode()
    {
        List<Order> orders = [];
        for (int i = 0; i < 12; i++) orders.Add(await _world.PlaceAsync(minutesAgo: i));
        using HttpClient owner = await _world.LoginAsync("owner-a");

        using JsonDocument second = await GetJsonAsync(owner, "/api/v1/owner/orders/page?page=2&pageSize=10");
        Assert.Equal(12, second.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, second.RootElement.GetProperty("items").GetArrayLength());

        string code = orders[5].Code;
        using JsonDocument found = await GetJsonAsync(owner, $"/api/v1/owner/orders/page?q={code.ToLowerInvariant()}");
        Assert.Equal(code, Assert.Single(found.RootElement.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());

        using JsonDocument none = await GetJsonAsync(owner, "/api/v1/owner/orders/page?status=Completed");
        Assert.Equal(0, none.RootElement.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task ManagerExportsOnlyOwnBranchOrders()
    {
        await _world.PlaceAsync(_world.BranchA);
        await _world.PlaceAsync(_world.BranchB);
        using HttpClient manager = await _world.LoginAsync("manager-a");

        using HttpResponseMessage response = await manager.GetAsync("/api/v1/manager/orders/export", Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using XLWorkbook book = new(await response.Content.ReadAsStreamAsync(Token));
        IXLWorksheet sheet = book.Worksheet(1);
        Assert.Equal("Mã đơn", sheet.Cell(4, 1).GetString());
        Assert.False(sheet.Cell(5, 1).IsEmpty());
        Assert.True(sheet.Cell(6, 1).IsEmpty());
        Assert.Equal("#,##0 \"₫\"", sheet.Cell(5, 8).Style.NumberFormat.Format);
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string url)
    {
        using HttpResponseMessage response = await client.GetAsync(url, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
    }
}
