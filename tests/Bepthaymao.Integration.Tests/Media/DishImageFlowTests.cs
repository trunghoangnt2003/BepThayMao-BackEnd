using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Integration.Tests.Infrastructure;

namespace Bepthaymao.Integration.Tests.Media;

/// <summary>Ảnh món qua MinIO (ADR-0022): presign, trình duyệt POST lên staging, lưu món mới mã hoá lại và công khai.</summary>
[Collection(SharedInfrastructure.Name)]
public sealed class DishImageFlowTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private static readonly HttpClient _minio = new();
    private AuthWorld _world = null!;

    public async ValueTask InitializeAsync() => _world = await AuthWorld.CreateAsync(infrastructure);

    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OwnerPresignsUploadsAndSavesDishWithPublicWebp()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        string key = await UploadAsync(owner, ImageFixtures.Png(640, 480), "image/png");

        using HttpResponseMessage created = await owner.PostAsJsonAsync("/api/v1/owner/dishes",
            new { name = "Xôi gà", price = 30000, category = "XoiMan", imageUploadKey = key }, Token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string imageUrl = await ImageUrlAsync(created);
        Assert.Matches(@"^/media/mon/[0-9a-f]{32}\.webp$", imageUrl);

        using HttpResponseMessage served = await _minio.GetAsync(PublicUrl(imageUrl), Token);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/webp", served.Content.Headers.ContentType?.MediaType);
        byte[] bytes = await served.Content.ReadAsByteArrayAsync(Token);
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));

        using HttpResponseMessage again = await owner.PostAsJsonAsync("/api/v1/owner/dishes",
            new { name = "Xôi gà 2", price = 30000, category = "XoiMan", imageUploadKey = key }, Token);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task UploadKeyOfAnotherOwnerIsNotFound()
    {
        HttpClient owner1 = await _world.ClientForAsync(AuthSubject.Owner1);
        HttpClient owner2 = await _world.ClientForAsync(AuthSubject.Owner2);
        string key = await UploadAsync(owner1, ImageFixtures.Png(64, 64), "image/png");

        using HttpResponseMessage stolen = await owner2.PostAsJsonAsync("/api/v1/owner/dishes",
            new { name = "Xôi lấy trộm", price = 1, category = "XoiMan", imageUploadKey = key }, Token);
        Assert.Equal(HttpStatusCode.NotFound, stolen.StatusCode);
    }

    [Fact]
    public async Task NonImageBytesReturn415AndPublishNothing()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        string key = await UploadAsync(owner, ImageFixtures.NotAnImage(), "image/jpeg");

        using HttpResponseMessage rejected = await owner.PostAsJsonAsync("/api/v1/owner/dishes",
            new { name = "Xôi giả", price = 1, category = "XoiMan", imageUploadKey = key }, Token);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, rejected.StatusCode);

        using HttpResponseMessage retry = await owner.PostAsJsonAsync("/api/v1/owner/dishes",
            new { name = "Xôi giả", price = 1, category = "XoiMan", imageUploadKey = key }, Token);
        Assert.Equal(HttpStatusCode.NotFound, retry.StatusCode);
    }

    [Fact]
    public async Task FreeTextImageUrlIsRejectedButUnchangedUrlIsKept()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        using HttpResponseMessage pasted = await owner.PostAsJsonAsync("/api/v1/owner/dishes",
            new { name = "Xôi link", price = 1, category = "XoiMan", imageUrl = "https://example.com/a.jpg" }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, pasted.StatusCode);

        string key = await UploadAsync(owner, ImageFixtures.Png(64, 64), "image/png");
        using HttpResponseMessage created = await owner.PostAsJsonAsync("/api/v1/owner/dishes",
            new { name = "Xôi gấc", price = 1, category = "XoiMan", imageUploadKey = key }, Token);
        string imageUrl = await ImageUrlAsync(created);
        string dishId = await IdAsync(created);

        using HttpResponseMessage renamed = await owner.PutAsJsonAsync($"/api/v1/owner/dishes/{dishId}",
            new { name = "Xôi gấc đỏ", price = 1, category = "XoiMan", imageUrl }, Token);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal(imageUrl, await ImageUrlAsync(renamed));

        using HttpResponseMessage swapped = await owner.PutAsJsonAsync($"/api/v1/owner/dishes/{dishId}",
            new { name = "Xôi gấc đỏ", price = 1, category = "XoiMan", imageUrl = "/media/mon/khac.webp" }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, swapped.StatusCode);
    }

    [Fact]
    public async Task OnlyTheChainAdminCanPresign()
    {
        HttpClient manager = await _world.ClientForAsync(AuthSubject.ManagerA1);
        using HttpResponseMessage denied = await manager.PostAsJsonAsync("/api/v1/owner/media/uploads", new { contentType = "image/png" }, Token);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        using HttpResponseMessage gif = await owner.PostAsJsonAsync("/api/v1/owner/media/uploads", new { contentType = "image/gif" }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, gif.StatusCode);
    }

    private static async Task<string> UploadAsync(HttpClient owner, byte[] body, string contentType)
    {
        using HttpResponseMessage presign = await owner.PostAsJsonAsync("/api/v1/owner/media/uploads", new { contentType }, Token);
        Assert.Equal(HttpStatusCode.OK, presign.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await presign.Content.ReadAsStringAsync(Token));
        using MultipartFormDataContent form = [];
        foreach (JsonProperty field in json.RootElement.GetProperty("fields").EnumerateObject())
            form.Add(new StringContent(field.Value.GetString()!), field.Name);
        ByteArrayContent file = new(body);
        file.Headers.ContentType = new(contentType);
        form.Add(file, "file", "anh");
        using HttpResponseMessage posted = await _minio.PostAsync(json.RootElement.GetProperty("uploadUrl").GetString(), form, Token);
        Assert.True(posted.IsSuccessStatusCode, await posted.Content.ReadAsStringAsync(Token));
        return json.RootElement.GetProperty("uploadKey").GetString()!;
    }

    /// <summary>Prod: Traefik chuyển /media/ sang bucket media; test gọi thẳng bucket theo tiền tố của world.</summary>
    private string PublicUrl(string imageUrl) => $"{infrastructure.MinioEndpoint}/{_world.MediaPrefix}-media/{imageUrl["/media/".Length..]}";

    private static async Task<string> ImageUrlAsync(HttpResponseMessage response)
    {
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return json.RootElement.GetProperty("imageUrl").GetString()!;
    }

    private static async Task<string> IdAsync(HttpResponseMessage response)
    {
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return json.RootElement.GetProperty("id").GetString()!;
    }
}
