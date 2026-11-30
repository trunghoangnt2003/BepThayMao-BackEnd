using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Integration.Tests.Infrastructure;

namespace Bepthaymao.Integration.Tests.Media;

/// <summary>Ảnh banner dùng chung luồng presign của ảnh món (ADR-0022).</summary>
[Collection(SharedInfrastructure.Name)]
public sealed class BannerImageFlowTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private static readonly HttpClient _minio = new();
    private AuthWorld _world = null!;

    public async ValueTask InitializeAsync() => _world = await AuthWorld.CreateAsync(infrastructure);

    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BannerSavedWithUploadKeyGetsPublicBannerWebp()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        string key = await UploadAsync(owner);
        using HttpResponseMessage created = await owner.PostAsJsonAsync("/api/v1/owner/shop-content/banners",
            new { title = "Xôi mới", sortOrder = 0, isActive = true, imageUploadKey = key }, Token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string imageUrl = await ReadAsync(created, "imageUrl");
        Assert.Matches(@"^/media/banner/[0-9a-f]{32}\.webp$", imageUrl);

        using HttpResponseMessage served = await _minio.GetAsync($"{infrastructure.MinioEndpoint}/{_world.MediaPrefix}-media/{imageUrl["/media/".Length..]}", Token);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
    }

    [Fact]
    public async Task EditingTitleKeepsImageButNewPastedUrlIsRejected()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        using HttpResponseMessage pasted = await owner.PostAsJsonAsync("/api/v1/owner/shop-content/banners",
            new { title = "Link", sortOrder = 0, isActive = true, imageUrl = "https://example.com/b.jpg" }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, pasted.StatusCode);

        string key = await UploadAsync(owner);
        using HttpResponseMessage created = await owner.PostAsJsonAsync("/api/v1/owner/shop-content/banners",
            new { title = "Xôi mới", sortOrder = 0, isActive = true, imageUploadKey = key }, Token);
        string imageUrl = await ReadAsync(created, "imageUrl");
        string id = await ReadAsync(created, "id");

        using HttpResponseMessage renamed = await owner.PutAsJsonAsync($"/api/v1/owner/shop-content/banners/{id}",
            new { title = "Xôi mới về", sortOrder = 0, isActive = true, imageUrl }, Token);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal(imageUrl, await ReadAsync(renamed, "imageUrl"));
    }

    private static async Task<string> UploadAsync(HttpClient owner)
    {
        using HttpResponseMessage presign = await owner.PostAsJsonAsync("/api/v1/owner/media/uploads", new { contentType = "image/jpeg" }, Token);
        using JsonDocument json = JsonDocument.Parse(await presign.Content.ReadAsStringAsync(Token));
        using MultipartFormDataContent form = [];
        foreach (JsonProperty field in json.RootElement.GetProperty("fields").EnumerateObject())
            form.Add(new StringContent(field.Value.GetString()!), field.Name);
        ByteArrayContent file = new(ImageFixtures.Jpeg(1200, 400));
        file.Headers.ContentType = new("image/jpeg");
        form.Add(file, "file", "banner");
        using HttpResponseMessage posted = await _minio.PostAsync(json.RootElement.GetProperty("uploadUrl").GetString(), form, Token);
        Assert.True(posted.IsSuccessStatusCode);
        return json.RootElement.GetProperty("uploadKey").GetString()!;
    }

    private static async Task<string> ReadAsync(HttpResponseMessage response, string property)
    {
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return json.RootElement.GetProperty(property).GetString()!;
    }
}
