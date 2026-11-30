namespace Bepthaymao.Application.Media;

/// <summary>Loại ảnh công khai; quyết định thư mục trong bucket media (ADR-0022).</summary>
public enum MediaKind
{
    Dish,
    Banner,
}

/// <summary>Presigned POST để trình duyệt tải thẳng lên bucket tạm, kèm presigned GET để xem trước.</summary>
public sealed record PresignedUploadDto(string UploadUrl, IReadOnlyDictionary<string, string> Fields, string PreviewUrl,
    string UploadKey, DateTimeOffset ExpiresAt);

/// <summary>Kho ảnh S3: bucket tạm riêng tư theo Owner và bucket công khai cho ảnh đã mã hoá lại.</summary>
public interface IMediaStorage
{
    Task<PresignedUploadDto> PresignUploadAsync(Guid ownerId, string contentType, CancellationToken cancellationToken);

    /// <summary>Mở object tạm của đúng Owner; null khi không có hoặc key không thuộc Owner đó. Key không chứa ownerId thô.</summary>
    Task<Stream?> OpenStagedAsync(Guid ownerId, string uploadKey, CancellationToken cancellationToken);

    /// <summary>Ghi WebP vào bucket công khai, trả đường dẫn trên site, ví dụ <c>/media/mon/&lt;uuid&gt;.webp</c>.</summary>
    Task<string> PublishWebpAsync(MediaKind kind, byte[] webp, CancellationToken cancellationToken);

    Task DeleteStagedAsync(string uploadKey, CancellationToken cancellationToken);
}

public static class MediaRules
{
    public static readonly TimeSpan PresignLifetime = TimeSpan.FromMinutes(10);
    public const string CacheControl = "public, max-age=31536000, immutable";
    public static readonly IReadOnlySet<string> ContentTypes = new HashSet<string>(StringComparer.Ordinal) { "image/jpeg", "image/png", "image/webp" };

    public static string Folder(MediaKind kind) => kind == MediaKind.Banner ? "banner" : "mon";
}
