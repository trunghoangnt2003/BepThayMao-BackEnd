using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Integration.Tests.Infrastructure;

namespace Bepthaymao.Integration.Tests.Menu;

/// <summary>Danh mục động: ba nhóm cũ cộng một nhóm ăn kèm duy nhất, đổi tên không làm mất hay nhân đôi chức năng ăn kèm.</summary>
public sealed class CategoryEndpointTests(InfrastructureFixture infrastructure) : IClassFixture<InfrastructureFixture>
{
    [Fact]
    public async Task RenamingTheAddonGroupKeepsExactlyOneAddonGroup()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using AuthWorld world = await AuthWorld.CreateAsync(infrastructure);
        HttpClient owner = await world.ClientForAsync(AuthSubject.Owner1);

        JsonElement[] first = await ListAsync(owner);
        Assert.Equal(["Xôi mặn", "Xôi ngọt", "Chay", "Đồ ăn kèm"], first.Select(value => value.GetProperty("name").GetString()));
        JsonElement addon = Assert.Single(first, value => value.GetProperty("isAddon").GetBoolean());

        using HttpResponseMessage renamed = await owner.PutAsJsonAsync($"/api/v1/owner/menu/categories/{addon.GetProperty("id").GetGuid()}",
            new { name = "Món phụ", sortOrder = 3, isActive = true }, token);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);

        JsonElement[] second = await ListAsync(owner);
        Assert.Equal(4, second.Length);
        Assert.Equal("Món phụ", Assert.Single(second, value => value.GetProperty("isAddon").GetBoolean()).GetProperty("name").GetString());

        using HttpResponseMessage hidden = await owner.PutAsJsonAsync($"/api/v1/owner/menu/categories/{addon.GetProperty("id").GetGuid()}",
            new { name = "Món phụ", sortOrder = 3, isActive = false }, token);
        Assert.Equal(HttpStatusCode.BadRequest, hidden.StatusCode);
    }

    private static async Task<JsonElement[]> ListAsync(HttpClient client)
    {
        using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync("/api/v1/owner/menu/categories", TestContext.Current.CancellationToken));
        return [.. json.RootElement.EnumerateArray().Select(value => value.Clone())];
    }
}
