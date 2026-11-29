namespace Bepthaymao.Application.Telegram;

/// <summary>Nhận update từ webhook Telegram: ghi bền vững rồi để Worker xử lý. Người gọi đã kiểm secret.</summary>
public interface ITelegramWebhookIngest
{
    /// <summary>Trả <c>true</c> khi update mới được ghi; <c>false</c> khi trùng <c>update_id</c> hoặc loại không hỗ trợ.</summary>
    Task<bool> ReceiveAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken);
}
