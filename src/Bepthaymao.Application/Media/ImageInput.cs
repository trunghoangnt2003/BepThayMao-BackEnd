using Bepthaymao.Application.Abstractions.Errors;

namespace Bepthaymao.Application.Media;

/// <summary>Ảnh mới chỉ vào qua imageUploadKey (ADR-0022); imageUrl chỉ được giữ nguyên hoặc bỏ.</summary>
internal static class ImageInput
{
    public const string PasteRejected = "Tải ảnh lên thay vì dán đường dẫn.";

    public static async Task<string?> ResolveAsync(StagedImagePublisher publisher, Guid ownerId, string? uploadKey, string? imageUrl,
        string? current, MediaKind kind, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(uploadKey))
            return await publisher.PublishAsync(ownerId, uploadKey, kind, cancellationToken);
        string? requested = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl.Trim();
        if (requested is not null && requested != current)
            throw new ValidationException(new Dictionary<string, string[]> { ["imageUrl"] = [PasteRejected] });
        return requested;
    }
}
