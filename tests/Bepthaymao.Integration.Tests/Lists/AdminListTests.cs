using System.Net;
using System.Text.Json;
using Bepthaymao.Integration.Tests.Infrastructure;
using ClosedXML.Excel;

namespace Bepthaymao.Integration.Tests.Lists;

/// <summary>Chuẩn danh sách admin: endpoint /page phân trang + tìm kiếm, /export trả .xlsx cùng bộ lọc.</summary>
[Collection(SharedInfrastructure.Name)]
public sealed class AdminListTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private AuthWorld _world = null!;

    public async ValueTask InitializeAsync() => _world = await AuthWorld.CreateAsync(infrastructure);

    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PageReturnsTotalAndSlice()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        using JsonDocument json = await GetJsonAsync(owner, "/api/v1/owner/branches/page?page=1&pageSize=10");
        Assert.Equal(2, json.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(10, json.RootElement.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, json.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task SearchMatchesAnyVisibleColumn()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        using JsonDocument all = await GetJsonAsync(owner, "/api/v1/owner/branches/page");
        string name = all.RootElement.GetProperty("items")[0].GetProperty("name").GetString()!;
        using JsonDocument found = await GetJsonAsync(owner, $"/api/v1/owner/branches/page?q={Uri.EscapeDataString(name.ToUpperInvariant())}");
        Assert.Equal(1, found.RootElement.GetProperty("totalCount").GetInt32());
        using JsonDocument none = await GetJsonAsync(owner, "/api/v1/owner/branches/page?q=khong-co-dau");
        Assert.Equal(0, none.RootElement.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task UnsupportedPageSizeIsRejected()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        using HttpResponseMessage response = await owner.GetAsync("/api/v1/owner/branches/page?pageSize=7", Token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ExportIsStyledWorkbookOfFilteredRows()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        using HttpResponseMessage response = await owner.GetAsync("/api/v1/owner/branches/export", Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", response.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith(".xlsx", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        using XLWorkbook book = new(await response.Content.ReadAsStreamAsync(Token));
        IXLWorksheet sheet = book.Worksheet(1);
        Assert.Equal("Cơ sở", sheet.Cell(1, 1).GetString());
        Assert.Equal("Tên cơ sở", sheet.Cell(4, 1).GetString());
        Assert.True(sheet.Cell(4, 1).Style.Font.Bold);
        Assert.Equal(4, sheet.SheetView.SplitRow);
        Assert.True(sheet.AutoFilter.IsEnabled);
        Assert.False(sheet.Cell(6, 1).IsEmpty());
        Assert.True(sheet.Cell(7, 1).IsEmpty());
    }

    [Theory]
    [InlineData("/api/v1/owner/menu/categories")]
    [InlineData("/api/v1/owner/dishes")]
    [InlineData("/api/v1/owner/shop-content/banners")]
    [InlineData("/api/v1/owner/staff")]
    [InlineData("/api/v1/owner/roles")]
    [InlineData("/api/v1/owner/telegram/connections")]
    [InlineData("/api/v1/owner/branches/{A1}/dishes")]
    public async Task EveryOwnerListHasPageAndExport(string list)
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        string path = list.Replace("{A1}", _world.BranchA1.ToString(), StringComparison.Ordinal);
        using JsonDocument page = await GetJsonAsync(owner, $"{path}/page?pageSize=50");
        Assert.Equal(50, page.RootElement.GetProperty("pageSize").GetInt32());
        using HttpResponseMessage export = await owner.GetAsync($"{path}/export", Token);
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        using XLWorkbook book = new(await export.Content.ReadAsStreamAsync(Token));
        Assert.False(book.Worksheet(1).Cell(4, 1).IsEmpty());
    }

    [Fact]
    public async Task ManagerPagesOwnStock()
    {
        HttpClient manager = await _world.ClientForAsync(AuthSubject.ManagerA1);
        using JsonDocument page = await GetJsonAsync(manager, "/api/v1/manager/dishes/page?isAvailable=true");
        Assert.True(page.RootElement.TryGetProperty("totalCount", out _));
    }

    [Fact]
    public async Task ManagerCannotReadOwnerList()
    {
        HttpClient manager = await _world.ClientForAsync(AuthSubject.ManagerA1);
        using HttpResponseMessage page = await manager.GetAsync("/api/v1/owner/branches/page", Token);
        using HttpResponseMessage export = await manager.GetAsync("/api/v1/owner/branches/export", Token);
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, export.StatusCode);
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string url)
    {
        using HttpResponseMessage response = await client.GetAsync(url, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
    }
}
