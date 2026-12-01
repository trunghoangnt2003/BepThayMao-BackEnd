using System.Globalization;
using Bepthaymao.Application.Orders;
using Bepthaymao.Domain.Orders;
using QRCoder;
using SkiaSharp;

namespace Bepthaymao.Infrastructure.Printing;

internal static class EscPosReceipt
{
    private static readonly CultureInfo _culture = CultureInfo.GetCultureInfo("vi-VN");

    public static byte[] Render(ReceiptPrinterSettings settings, string branch, Order? order, Uri? lookup, string? logoPath, string? fontPath)
    {
        using MemoryStream bytes = new();
        if (order is null || settings.Copy is ReceiptCopy.Customer or ReceiptCopy.Both)
            WriteCopy(bytes, settings.Width, branch, order, false, lookup, logoPath, fontPath);
        if (order is not null && settings.Copy is ReceiptCopy.Kitchen or ReceiptCopy.Both)
            WriteCopy(bytes, settings.Width, branch, order, true, null, logoPath, fontPath);
        return bytes.ToArray();
    }

    private static void WriteCopy(Stream stream, int width, string branch, Order? order, bool kitchen, Uri? lookup, string? logoPath, string? fontPath)
    {
        stream.Write([27, 64]);
        int dots = width == 58 ? 384 : 576;
        using SKTypeface? font = LoadFont(fontPath);
        if (!string.IsNullOrEmpty(logoPath) && File.Exists(logoPath)) WriteLogo(stream, dots, logoPath);
        WriteText(stream, dots, kitchen ? "Phiếu bếp" : "Bếp Thầy Mão", 32, font);
        WriteText(stream, dots, branch, 22, font);
        if (order is null)
        {
            WriteText(stream, dots, "In thử · Tiếng Việt", 24, font);
        }
        else
        {
            WriteOrder(stream, dots, order, kitchen, font);
        }
        if (lookup is not null) WriteQr(stream, dots, lookup);
        stream.Write([10, 10, 10, 29, 86, 0]);
    }

    private static SKTypeface? LoadFont(string? path) => !string.IsNullOrEmpty(path) && File.Exists(path)
        ? SKTypeface.FromFile(path) : SKTypeface.FromFamilyName("sans-serif");

    private static void WriteOrder(Stream stream, int width, Order order, bool kitchen, SKTypeface? font)
    {
        WriteText(stream, width, order.Code, 42, font);
        DateTimeOffset local = order.CreatedAt.ToOffset(TimeSpan.FromHours(7));
        WriteText(stream, width, local.ToString("dd/MM/yyyy HH:mm", _culture), 22, font);
        foreach (OrderItem item in order.Items)
        {
            string name = $"{item.Quantity} × {item.DishName}";
            if (!kitchen) name += $"   {Money(item.LineTotal)}";
            WriteText(stream, width, name, kitchen ? 26 : 22, font);
            foreach (OrderItemAddon addon in item.Addons)
                WriteText(stream, width, $"  + {addon.Quantity} × {addon.DishName} mỗi suất", 22, font);
        }
        if (!string.IsNullOrEmpty(order.Note)) WriteText(stream, width, $"Ghi chú: {order.Note}", 26, font);
        if (kitchen && !string.IsNullOrEmpty(order.InternalNote)) WriteText(stream, width, $"Nội bộ: {order.InternalNote}", 26, font);
        if (!kitchen) WriteText(stream, width, $"Tổng: {Money(order.ItemsTotal)}", 28, font);
    }

    private static string Money(long value) => value.ToString("N0", _culture) + " đ";

    private static void WriteText(Stream stream, int width, string text, int size, SKTypeface? typeface)
    {
        using SKFont font = new(typeface ?? SKTypeface.Default, size);
        using SKPaint ink = new() { Color = SKColors.Black, IsAntialias = true };
        foreach (string line in Wrap(text, width - 24, font))
        {
            int height = size + 10;
            using SKBitmap bitmap = new(width, height);
            using SKCanvas canvas = new(bitmap);
            canvas.Clear(SKColors.White);
            canvas.DrawText(line, 12, size, SKTextAlign.Left, font, ink);
            WriteBitmap(stream, bitmap);
        }
    }

    private static IEnumerable<string> Wrap(string text, int width, SKFont font)
    {
        string line = "";
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            if (element == "\r") continue;
            if (element == "\n" || font.MeasureText(line + element) > width)
            {
                yield return line;
                line = "";
            }
            if (element != "\n") line += element;
        }
        if (line.Length > 0) yield return line;
    }

    private static void WriteLogo(Stream stream, int width, string path)
    {
        using SKBitmap? image = SKBitmap.Decode(path);
        if (image is null) return;
        int head = 100;
        using SKBitmap bitmap = new(width, head);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(SKColors.White);
        float fit = Math.Min(180f / image.Width, (float)head / image.Height);
        float left = (width - image.Width * fit) / 2;
        canvas.DrawBitmap(image, new SKRect(left, 0, left + image.Width * fit, image.Height * fit), new SKSamplingOptions(SKFilterMode.Linear));
        WriteBitmap(stream, bitmap);
    }

    private static void WriteQr(Stream stream, int width, Uri lookup)
    {
        using QRCodeGenerator generator = new();
        using QRCodeData qr = generator.CreateQrCode(lookup.AbsoluteUri, QRCodeGenerator.ECCLevel.M);
        int scale = Math.Max(2, 160 / qr.ModuleMatrix.Count);
        int height = qr.ModuleMatrix.Count * scale;
        using SKBitmap bitmap = new(width, height);
        using SKCanvas canvas = new(bitmap);
        using SKPaint ink = new() { Color = SKColors.Black };
        canvas.Clear(SKColors.White);
        int left = (width - height) / 2;
        for (int y = 0; y < qr.ModuleMatrix.Count; y++)
        {
            for (int x = 0; x < qr.ModuleMatrix.Count; x++)
                if (qr.ModuleMatrix[y][x]) canvas.DrawRect(left + x * scale, y * scale, scale, scale, ink);
        }
        WriteBitmap(stream, bitmap);
    }

    private static void WriteBitmap(Stream stream, SKBitmap bitmap)
    {
        int width = bitmap.Width / 8;
        int height = bitmap.Height;
        stream.Write([29, 118, 48, 0, (byte)width, 0, (byte)(height & 255), (byte)(height >> 8)]);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte packed = 0;
                for (int bit = 0; bit < 8; bit++)
                    if (bitmap.GetPixel(x * 8 + bit, y).Red < 128) packed |= (byte)(128 >> bit);
                stream.WriteByte(packed);
            }
        }
    }
}
