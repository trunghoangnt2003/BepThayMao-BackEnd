using Bepthaymao.Infrastructure.Printing;
using SkiaSharp;

namespace Bepthaymao.Integration.Tests.Printing;

/// <summary>Xem trước giải mã đúng chuỗi ESC/POS gửi máy in: ảnh raster, xuống dòng và đường cắt.</summary>
public sealed class EscPosPreviewTests
{
    [Fact]
    public void RasterBlocksBecomeBlackPixelsAtThePaperWidth()
    {
        // Ảnh 16 x 2 điểm: hàng đầu 8 điểm trái đen, hàng hai 8 điểm phải đen.
        byte[] escpos = [27, 64, 29, 118, 48, 0, 2, 0, 2, 0, 0xFF, 0x00, 0x00, 0xFF];
        using SKBitmap image = Decode(EscPosPreview.ToPng(escpos, 16));
        Assert.Equal(16, image.Width);
        Assert.True(Dark(image.GetPixel(0, 0)));
        Assert.False(Dark(image.GetPixel(8, 0)));
        Assert.False(Dark(image.GetPixel(0, 1)));
        Assert.True(Dark(image.GetPixel(15, 1)));
    }

    [Fact]
    public void LineFeedsAddSpaceAndACutDrawsADashedLine()
    {
        byte[] escpos = [27, 64, 29, 118, 48, 0, 1, 0, 1, 0, 0xFF, 10, 10, 29, 86, 0];
        using SKBitmap image = Decode(EscPosPreview.ToPng(escpos, 32));
        Assert.True(image.Height > 1 + 2 * EscPosPreview.LineFeedDots);
        int cutRow = image.Height - EscPosPreview.CutMarginDots;
        Assert.Contains(Enumerable.Range(0, image.Width), x => Dark(image.GetPixel(x, cutRow)));
        Assert.Contains(Enumerable.Range(0, image.Width), x => !Dark(image.GetPixel(x, cutRow)));
    }

    [Fact]
    public void RealReceiptForEightyMillimetrePaperIsFiveHundredSeventySixDotsWide()
    {
        byte[] escpos = EscPosReceipt.Render(new(Application.Orders.ReceiptPrinterMode.Lan, 80, Application.Orders.ReceiptCopy.Both, "192.168.1.2", false),
            "Cầu Giấy", EscPosReceipt.SampleOrder(DateTimeOffset.UtcNow), null, null, null, "1 Phố Mẫu, Cầu Giấy", "0900000000");
        using SKBitmap image = Decode(EscPosPreview.ToPng(escpos, 576));
        Assert.Equal(576, image.Width);
        Assert.True(image.Height > 300);
    }

    [Fact]
    public void RealReceiptForFiftyEightMillimetrePaperIsThreeHundredEightyFourDotsWide()
    {
        byte[] escpos = EscPosReceipt.Render(new(Application.Orders.ReceiptPrinterMode.Usb, 58, Application.Orders.ReceiptCopy.Both, "XP-58", false),
            "Cầu Giấy", EscPosReceipt.SampleOrder(DateTimeOffset.UtcNow), null, null, null, "1 Phố Mẫu, Cầu Giấy", "0900000000");
        using SKBitmap image = Decode(EscPosPreview.ToPng(escpos, 384));
        Assert.Equal(384, image.Width);
        Assert.True(image.Height > 300);
    }

    private static SKBitmap Decode(byte[] png) => SKBitmap.Decode(png) ?? throw new InvalidOperationException("Không phải PNG.");

    private static bool Dark(SKColor color) => color.Red < 128;
}
