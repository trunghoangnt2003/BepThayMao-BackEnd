using SkiaSharp;

namespace Bepthaymao.Infrastructure.Printing;

/// <summary>
/// Dựng ảnh PNG từ chính chuỗi ESC/POS gửi máy in, nên xem trước giống từng điểm với phiếu thật.
/// Hiểu các lệnh mà <see cref="EscPosReceipt"/> phát: ESC @, GS v 0 (ảnh raster), LF và GS V (cắt giấy).
/// </summary>
public static class EscPosPreview
{
    /// <summary>Chiều cao một lần xuống dòng (khoảng dòng mặc định của máy in nhiệt).</summary>
    public const int LineFeedDots = 30;
    /// <summary>Khoảng trống trên dưới đường cắt.</summary>
    public const int CutMarginDots = 12;

    public static byte[] ToPng(ReadOnlySpan<byte> escpos, int paperDots)
    {
        List<SKBitmap> blocks = [];
        try
        {
            int i = 0;
            while (i < escpos.Length)
            {
                if (Matches(escpos, i, 27, 64)) i += 2;
                else if (Matches(escpos, i, 29, 118, 48) && i + 8 <= escpos.Length)
                    i = ReadRaster(escpos, i, paperDots, blocks);
                else if (Matches(escpos, i, 29, 86))
                {
                    blocks.Add(Cut(paperDots));
                    i += escpos.Length > i + 2 && escpos[i + 2] is 65 or 66 ? 4 : 3;
                }
                else
                {
                    if (escpos[i] == 10) blocks.Add(Blank(paperDots, LineFeedDots));
                    i++;
                }
            }
            return Stack(blocks, paperDots);
        }
        finally
        {
            foreach (SKBitmap block in blocks) block.Dispose();
        }
    }

    private static bool Matches(ReadOnlySpan<byte> data, int at, params ReadOnlySpan<byte> prefix) =>
        at + prefix.Length <= data.Length && data.Slice(at, prefix.Length).SequenceEqual(prefix);

    private static int ReadRaster(ReadOnlySpan<byte> data, int at, int paperDots, List<SKBitmap> blocks)
    {
        int widthBytes = data[at + 4] | (data[at + 5] << 8);
        int height = data[at + 6] | (data[at + 7] << 8);
        int start = at + 8;
        int length = widthBytes * height;
        if (start + length > data.Length || height == 0) return data.Length;
        SKBitmap bitmap = Blank(paperDots, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < widthBytes * 8 && x < paperDots; x++)
                if ((data[start + y * widthBytes + x / 8] & (128 >> (x % 8))) != 0) bitmap.SetPixel(x, y, SKColors.Black);
        blocks.Add(bitmap);
        return start + length;
    }

    private static SKBitmap Blank(int width, int height)
    {
        SKBitmap bitmap = new(width, height);
        bitmap.Erase(SKColors.White);
        return bitmap;
    }

    private static SKBitmap Cut(int width)
    {
        SKBitmap bitmap = Blank(width, CutMarginDots * 2);
        for (int x = 0; x < width; x++)
            if (x / 8 % 2 == 0) bitmap.SetPixel(x, bitmap.Height - CutMarginDots, SKColors.Black);
        return bitmap;
    }

    private static byte[] Stack(List<SKBitmap> blocks, int width)
    {
        int height = Math.Max(1, blocks.Sum(block => block.Height));
        using SKBitmap page = Blank(width, height);
        using (SKCanvas canvas = new(page))
        {
            int y = 0;
            foreach (SKBitmap block in blocks)
            {
                using SKImage piece = SKImage.FromBitmap(block);
                canvas.DrawImage(piece, 0, y, new SKSamplingOptions(SKFilterMode.Nearest));
                y += block.Height;
            }
        }
        using SKImage image = SKImage.FromBitmap(page);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
