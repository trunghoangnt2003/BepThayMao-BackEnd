namespace Bepthaymao.Application.Abstractions.Errors;

/// <summary>Dịch vụ phụ thuộc (ví dụ kho ảnh) tạm không phản hồi; thông điệp tiếng Việt hiển thị cho Owner, map sang 503.</summary>
public sealed class ServiceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
