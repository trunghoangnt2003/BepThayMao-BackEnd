using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Messaging;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Menu;

namespace Bepthaymao.Application.Media;

/// <summary>Xin presigned POST để trình duyệt tải ảnh lên bucket tạm (ADR-0022).</summary>
public sealed record PresignMediaUploadCommand(string ContentType) : ICommand<PresignedUploadDto>;

internal sealed class PresignMediaUploadCommandHandler(ICurrentUser currentUser, IMediaStorage storage)
    : ICommandHandler<PresignMediaUploadCommand, PresignedUploadDto>
{
    public async Task<PresignedUploadDto> Handle(PresignMediaUploadCommand command, CancellationToken cancellationToken)
    {
        Guid ownerId = currentUser.OwnerId ?? throw new ForbiddenException();
        if (!MediaRules.ContentTypes.Contains(command.ContentType))
            throw new ValidationException(new Dictionary<string, string[]> { ["contentType"] = ["Chỉ nhận ảnh JPEG, PNG hoặc WebP."] });
        return await storage.PresignUploadAsync(ownerId, command.ContentType, cancellationToken);
    }
}

/// <summary>Biến ảnh tạm của Owner thành ảnh công khai: kiểm owner, mã hoá lại WebP, ghi bucket media, xoá object tạm.</summary>
public sealed class StagedImagePublisher(IMediaStorage storage, IDishImageProcessor processor)
{
    public async Task<string> PublishAsync(Guid ownerId, string uploadKey, MediaKind kind, CancellationToken cancellationToken)
    {
        Stream? staged = await storage.OpenStagedAsync(ownerId, uploadKey, cancellationToken) ?? throw new NotFoundException();
        byte[] webp;
        try
        {
            await using (staged) webp = await Task.Run(() => processor.ToWebp(staged), cancellationToken);
        }
        catch (UnsupportedMediaTypeException)
        {
            await DeleteQuietlyAsync(uploadKey);
            throw;
        }
        string path = await storage.PublishWebpAsync(kind, webp, cancellationToken);
        await DeleteQuietlyAsync(uploadKey);
        return path;
    }

    /// <summary>Object tạm còn sót thì vòng đời 1 ngày của bucket sẽ dọn; không làm hỏng việc lưu vì lỗi xoá.</summary>
    private async Task DeleteQuietlyAsync(string uploadKey)
    {
        try { await storage.DeleteStagedAsync(uploadKey, CancellationToken.None); }
        catch (Exception error) when (error is not OperationCanceledException) { }
    }
}
