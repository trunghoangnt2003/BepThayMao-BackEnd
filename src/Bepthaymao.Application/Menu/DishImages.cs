namespace Bepthaymao.Application.Menu;

/// <summary>Giới hạn và quy ước ảnh món (D-10). "2 MB" hiểu là 2 MiB (A-04-1).</summary>
public static class DishImageRules
{
    public const long MaxBytes = 2_097_152;
    public const long MaxPixels = 40_000_000;
    public const int MaxEdge = 1200;
    public const int WebpQuality = 80;
}

/// <summary>Giải mã, xoay theo EXIF, thu nhỏ và mã hóa lại thành WebP không metadata.</summary>
public interface IDishImageProcessor
{
    byte[] ToWebp(Stream content);
}
