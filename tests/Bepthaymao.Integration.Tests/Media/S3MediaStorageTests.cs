using System.Net;
using Bepthaymao.Application.Media;
using Bepthaymao.Infrastructure.Media;
using Bepthaymao.Integration.Tests.Infrastructure;

namespace Bepthaymao.Integration.Tests.Media;

/// <summary>Kho ảnh MinIO (ADR-0022): presigned POST khoá key/loại/cỡ, bucket tạm riêng tư theo Owner, bucket media đọc công khai.</summary>
[Collection(SharedInfrastructure.Name)]
public sealed class S3MediaStorageTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private static readonly HttpClient _http = new();
    private readonly string _prefix = "t" + Guid.NewGuid().ToString("N")[..12];
    private S3MediaStorage _storage = null!;

    public async ValueTask InitializeAsync()
    {
        _storage = new S3MediaStorage(Options(infrastructure.MinioEndpoint), TimeProvider.System);
        await _storage.EnsureBucketsAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _storage.Dispose();
        return ValueTask.CompletedTask;
    }

    private S3MediaOptions Options(string publicBaseUrl) => new()
    {
        ServiceUrl = infrastructure.MinioEndpoint,
        PublicBaseUrl = publicBaseUrl,
        AccessKey = InfrastructureFixture.MinioUser,
        SecretKey = InfrastructureFixture.MinioPassword,
        MediaBucket = _prefix + "-media",
        StagingBucket = _prefix + "-staging",
    };

    [Fact]
    public async Task PresignSignsAgainstPublicBaseUrlAndLocksKeyAndType()
    {
        using S3MediaStorage publicSigner = new(Options("https://quan.example"), TimeProvider.System);
        Guid owner = Guid.NewGuid();
        PresignedUploadDto upload = await publicSigner.PresignUploadAsync(owner, "image/png", TestContext.Current.CancellationToken);

        Assert.StartsWith($"https://quan.example/{_prefix}-staging", upload.UploadUrl, StringComparison.Ordinal);
        Assert.StartsWith($"https://quan.example/{_prefix}-staging/{S3MediaStorage.OwnerSegment(owner)}/", upload.PreviewUrl, StringComparison.Ordinal);
        Assert.Contains("X-Amz-Signature", upload.PreviewUrl, StringComparison.Ordinal);
        Assert.Equal(upload.UploadKey, upload.Fields["key"]);
        Assert.StartsWith($"{S3MediaStorage.OwnerSegment(owner)}/", upload.UploadKey, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.ToString(), upload.UploadKey, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("image/png", upload.Fields["Content-Type"]);
        Assert.InRange(upload.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10.5));
    }

    [Fact]
    public async Task BrowserPostLandsInStagingForThatOwnerOnly()
    {
        Guid owner = Guid.NewGuid();
        PresignedUploadDto upload = await _storage.PresignUploadAsync(owner, "image/png", TestContext.Current.CancellationToken);
        byte[] body = [1, 2, 3, 4];

        using HttpResponseMessage posted = await PostAsync(upload, body, "image/png");
        Assert.True(posted.IsSuccessStatusCode, await posted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        await using (Stream? staged = await _storage.OpenStagedAsync(owner, upload.UploadKey, TestContext.Current.CancellationToken))
        {
            Assert.NotNull(staged);
            using MemoryStream copy = new();
            await staged.CopyToAsync(copy, TestContext.Current.CancellationToken);
            Assert.Equal(body, copy.ToArray());
        }
        Assert.Null(await _storage.OpenStagedAsync(Guid.NewGuid(), upload.UploadKey, TestContext.Current.CancellationToken));

        using HttpResponseMessage preview = await _http.GetAsync(upload.PreviewUrl, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);

        await _storage.DeleteStagedAsync(upload.UploadKey, TestContext.Current.CancellationToken);
        Assert.Null(await _storage.OpenStagedAsync(owner, upload.UploadKey, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PolicyRejectsFileOver2MiBAndOtherContentType()
    {
        Guid owner = Guid.NewGuid();
        PresignedUploadDto upload = await _storage.PresignUploadAsync(owner, "image/png", TestContext.Current.CancellationToken);

        using HttpResponseMessage tooBig = await PostAsync(upload, new byte[2_097_153], "image/png");
        Assert.False(tooBig.IsSuccessStatusCode);
        using HttpResponseMessage wrongType = await PostAsync(upload, [1, 2, 3], "text/html", forgedType: "text/html");
        Assert.False(wrongType.IsSuccessStatusCode);
        Assert.Null(await _storage.OpenStagedAsync(owner, upload.UploadKey, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PublishedWebpIsPublicAndImmutableWhileStagingIsPrivate()
    {
        string path = await _storage.PublishWebpAsync(MediaKind.Banner, [0x52, 0x49, 0x46, 0x46], TestContext.Current.CancellationToken);
        Assert.Matches(@"^/media/banner/[0-9a-f]{32}\.webp$", path);

        string key = path["/media/".Length..];
        using HttpResponseMessage served = await _http.GetAsync($"{infrastructure.MinioEndpoint}/{_prefix}-media/{key}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/webp", served.Content.Headers.ContentType?.MediaType);
        Assert.Equal(MediaRules.CacheControl, served.Headers.CacheControl?.ToString());

        using HttpResponseMessage listing = await _http.GetAsync($"{infrastructure.MinioEndpoint}/{_prefix}-media/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, listing.StatusCode);
        using HttpResponseMessage staging = await _http.GetAsync($"{infrastructure.MinioEndpoint}/{_prefix}-staging/x", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, staging.StatusCode);
    }

    [Fact]
    public async Task UnreachableStorageBecomes503()
    {
        S3MediaOptions dead = Options("http://127.0.0.1:1");
        dead.ServiceUrl = "http://127.0.0.1:1";
        using S3MediaStorage storage = new(dead, TimeProvider.System);
        await Assert.ThrowsAsync<Application.Abstractions.Errors.ServiceUnavailableException>(() =>
            storage.PublishWebpAsync(MediaKind.Dish, [1], TestContext.Current.CancellationToken));
    }

    private static async Task<HttpResponseMessage> PostAsync(PresignedUploadDto upload, byte[] body, string fileType, string? forgedType = null)
    {
        using MultipartFormDataContent form = [];
        foreach ((string name, string value) in upload.Fields)
            form.Add(new StringContent(name == "Content-Type" && forgedType is not null ? forgedType : value), name);
        ByteArrayContent file = new(body);
        file.Headers.ContentType = new(fileType);
        form.Add(file, "file", "anh");
        return await _http.PostAsync(upload.UploadUrl, form, TestContext.Current.CancellationToken);
    }
}
