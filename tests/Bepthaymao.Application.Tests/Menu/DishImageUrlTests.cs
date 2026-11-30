using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Media;
using Bepthaymao.Application.Menu;

namespace Bepthaymao.Application.Tests.Menu;

/// <summary>ADR-0022: ảnh mới chỉ vào qua imageUploadKey; imageUrl chỉ được giữ nguyên hoặc bỏ.</summary>
public sealed class DishImageUrlTests
{
    private static readonly Guid _owner = Guid.NewGuid();
    private readonly FakeStorage _storage = new();
    private readonly StagedImagePublisher _publisher;

    public DishImageUrlTests() => _publisher = new(_storage, new FakeProcessor());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("", "/media/mon/cu.webp", null)]
    [InlineData("/media/mon/cu.webp", "/media/mon/cu.webp", "/media/mon/cu.webp")]
    [InlineData("https://cdn.example.com/cu.jpg", "https://cdn.example.com/cu.jpg", "https://cdn.example.com/cu.jpg")]
    public async Task KeepsOrRemovesTheCurrentImage(string? requested, string? current, string? expected) =>
        Assert.Equal(expected, await ImageInput.ResolveAsync(_publisher, _owner, null, requested, current, MediaKind.Dish, Token));

    [Theory]
    [InlineData("https://example.com/moi.jpg", null)]
    [InlineData("/media/mon/khac.webp", "/media/mon/cu.webp")]
    [InlineData("javascript:alert(1)", null)]
    public async Task RejectsAnyNewPastedUrl(string requested, string? current)
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            ImageInput.ResolveAsync(_publisher, _owner, null, requested, current, MediaKind.Dish, Token));
        Assert.Equal([ImageInput.PasteRejected], error.Errors["imageUrl"]);
    }

    [Fact]
    public async Task UploadKeyPublishesWebpAndClearsStaging()
    {
        string? url = await ImageInput.ResolveAsync(_publisher, _owner, $"{_owner}/a", null, null, MediaKind.Banner, Token);
        Assert.Equal("/media/banner/x.webp", url);
        Assert.Equal([$"{_owner}/a"], _storage.Deleted);
    }

    [Fact]
    public async Task StorageOutageSurfacesAs503AndPublishesNothing()
    {
        _storage.Down = true;
        await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            ImageInput.ResolveAsync(_publisher, _owner, $"{_owner}/a", null, null, MediaKind.Dish, Token));
        Assert.Empty(_storage.Published);
    }

    private sealed class FakeProcessor : IDishImageProcessor
    {
        public byte[] ToWebp(Stream content) => [1];
    }

    private sealed class FakeStorage : IMediaStorage
    {
        public bool Down { get; set; }
        public List<string> Deleted { get; } = [];
        public List<MediaKind> Published { get; } = [];

        public Task<PresignedUploadDto> PresignUploadAsync(Guid ownerId, string contentType, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Stream?> OpenStagedAsync(Guid ownerId, string uploadKey, CancellationToken cancellationToken) =>
            Down ? throw new ServiceUnavailableException("down") : Task.FromResult<Stream?>(new MemoryStream([1, 2]));

        public Task<string> PublishWebpAsync(MediaKind kind, byte[] webp, CancellationToken cancellationToken)
        {
            Published.Add(kind);
            return Task.FromResult($"/media/{MediaRules.Folder(kind)}/x.webp");
        }

        public Task DeleteStagedAsync(string uploadKey, CancellationToken cancellationToken)
        {
            Deleted.Add(uploadKey);
            return Task.CompletedTask;
        }
    }
}
