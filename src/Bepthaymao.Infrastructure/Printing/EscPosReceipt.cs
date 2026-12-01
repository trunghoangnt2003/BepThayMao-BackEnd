using System.Globalization;
using Bepthaymao.Application.Orders;
using Bepthaymao.Domain.Orders;
using QRCoder;
using SkiaSharp;

namespace Bepthaymao.Infrastructure.Printing;

public static class EscPosReceipt
{
    // Không dùng culture vi-VN: API/Worker chạy InvariantGlobalization (không có ICU), GetCultureInfo("vi-VN") sẽ ném lỗi.
    private static readonly NumberFormatInfo _vnd = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    public static byte[] Render(
        ReceiptPrinterSettings settings,
        string branch,
        Order? order,
        Uri? lookup,
        string? logoPath,
        string? fontPath,
        string? branchAddress = null,
        string? branchPhone = null)
    {
        using MemoryStream bytes = new();
        if (order is null || settings.Copy is ReceiptCopy.Customer or ReceiptCopy.Both)
            WriteCopy(bytes, settings.Width, branch, branchAddress, branchPhone, order, false, lookup, logoPath, fontPath);
        if (order is not null && settings.Copy is ReceiptCopy.Kitchen or ReceiptCopy.Both)
            WriteCopy(bytes, settings.Width, branch, branchAddress, branchPhone, order, true, null, logoPath, fontPath);
        return bytes.ToArray();
    }

    /// <summary>Đơn mẫu cho xem trước: đủ món kèm, ghi chú khách và ghi chú nội bộ để thấy mọi phần của phiếu.</summary>
    public static Order SampleOrder(DateTimeOffset now)
    {
        Order order = Order.Place(Guid.Empty, "BTM-MAU01", Guid.Empty,
            new("Khách mẫu", "0900000000", "1 Phố Mẫu, Cầu Giấy", null, null, null, "Ít hành, thêm tương ớt"),
            [
                OrderItem.Create(Guid.Empty, Guid.Empty, "Xôi xéo", 35000, 2,
                    [new OrderItemAddon(Guid.Empty, "Chả lụa", 10000, 1), new OrderItemAddon(Guid.Empty, "Trứng ốp", 8000, 1)]),
                OrderItem.Create(Guid.Empty, Guid.Empty, "Xôi gà xé", 45000, 1),
            ],
            false, DateOnly.FromDateTime(now.UtcDateTime), now);
        order.SetInternalNote("Giao trước 7h");
        return order;
    }

    private static void WriteCopy(
        Stream stream,
        int width,
        string branch,
        string? branchAddress,
        string? branchPhone,
        Order? order,
        bool kitchen,
        Uri? lookup,
        string? logoPath,
        string? fontPath)
    {
        stream.Write([27, 64]);
        int dots = width == 58 ? 384 : 576;
        using SKTypeface? font = LoadFont(fontPath);
        if (order is null)
        {
            if (!string.IsNullOrEmpty(logoPath) && File.Exists(logoPath)) WriteLogo(stream, dots, logoPath);
            WriteCentered(stream, dots, "Bếp Thầy Mao", Scale(dots, 28), true, font);
            WriteCentered(stream, dots, branch, Scale(dots, 20), false, font);
            WriteCentered(stream, dots, "In thử · Tiếng Việt", Scale(dots, 22), false, font);
        }
        else if (kitchen)
        {
            WriteKitchenOrder(stream, dots, branch, order, font);
        }
        else
        {
            if (!string.IsNullOrEmpty(logoPath) && File.Exists(logoPath)) WriteLogo(stream, dots, logoPath);
            WriteCustomerOrder(stream, dots, branch, branchAddress, branchPhone, order, lookup, font);
        }
        stream.Write([10, 10, 10, 29, 86, 0]);
    }

    private static void WriteCustomerOrder(
        Stream stream,
        int dots,
        string branch,
        string? branchAddress,
        string? branchPhone,
        Order order,
        Uri? lookup,
        SKTypeface? font)
    {
        int titleSize = Scale(dots, 26);
        int bodySize = Scale(dots, 20);
        int smallSize = Scale(dots, 18);

        WriteCentered(stream, dots, "Bếp Thầy Mao", Scale(dots, 24), true, font);
        WriteCentered(stream, dots, branch, bodySize, false, font);
        if (!string.IsNullOrWhiteSpace(branchAddress))
            WriteCentered(stream, dots, branchAddress.Trim(), smallSize, false, font);
        if (!string.IsNullOrWhiteSpace(branchPhone))
            WriteCentered(stream, dots, branchPhone.Trim(), smallSize, false, font);

        WriteRule(stream, dots, dashed: false, thickness: 2);
        WriteCentered(stream, dots, "HÓA ĐƠN", titleSize, true, font);
        WriteBlank(stream, dots, 6);

        DateTimeOffset local = order.CreatedAt.ToOffset(TimeSpan.FromHours(7));
        string customerName = string.IsNullOrWhiteSpace(order.CustomerName) ? "Khách lẻ" : order.CustomerName.Trim();
        WriteMetaRow(stream, dots, "Số CT:", order.Code, bodySize, font);
        WriteMetaRow(stream, dots, "Ngày CT:", local.ToString("dd/MM/yyyy - HH:mm", CultureInfo.InvariantCulture), bodySize, font);
        WriteMetaRow(stream, dots, "Khách hàng:", customerName, bodySize, font);
        WriteMetaRow(stream, dots, "Điện thoại:", order.CustomerPhone, bodySize, font);
        if (!string.IsNullOrWhiteSpace(order.DeliveryAddress))
            WriteMetaRow(stream, dots, "Địa chỉ:", order.DeliveryAddress.Trim(), smallSize, font);

        WriteBlank(stream, dots, 8);
        WriteColumns(stream, dots, ["SL", "ĐGiá", "CK", "TTiền"], bodySize, true, font);
        WriteRule(stream, dots, dashed: false, thickness: 2);

        foreach (OrderItem item in order.Items)
        {
            WriteText(stream, dots, item.DishName, bodySize, false, font);
            long addonPerServing = 0;
            foreach (OrderItemAddon addon in item.Addons)
            {
                addonPerServing += addon.UnitPrice * addon.Quantity;
                WriteText(stream, dots, $"  + {addon.Quantity} × {addon.DishName} ({Num(addon.UnitPrice)})", smallSize, false, font);
            }
            long unitWithAddons = item.UnitPrice + addonPerServing;
            WriteColumns(stream, dots,
                [item.Quantity.ToString(CultureInfo.InvariantCulture), Num(unitWithAddons), "0", Num(item.LineTotal)],
                bodySize, false, font);
            WriteRule(stream, dots, dashed: true, thickness: 1);
        }

        WriteRule(stream, dots, dashed: false, thickness: 2);
        WriteSummaryRow(stream, dots, "Tổng cộng", $"{Num(order.ItemsTotal)} đ", Scale(dots, 24), true, font);

        if (!string.IsNullOrWhiteSpace(order.Note))
        {
            WriteBlank(stream, dots, 6);
            WriteText(stream, dots, $"Ghi chú: {order.Note}", smallSize, false, font);
        }
        if (lookup is not null)
        {
            WriteBlank(stream, dots, 10);
            WriteQr(stream, dots, lookup);
            WriteCentered(stream, dots, "Quét mã để tra cứu đơn", smallSize, false, font);
        }
    }

    private static void WriteKitchenOrder(Stream stream, int dots, string branch, Order order, SKTypeface? font)
    {
        int bodySize = Scale(dots, 20);
        int dishSize = Scale(dots, 28);
        int addonSize = Scale(dots, 22);
        int noteSize = Scale(dots, 22);

        WriteBanner(stream, dots, "PHIẾU BẾP", Scale(dots, 28), font);
        WriteBlank(stream, dots, 6);
        WriteCentered(stream, dots, branch, bodySize, true, font);
        WriteCentered(stream, dots, order.Code, Scale(dots, 42), true, font);

        DateTimeOffset local = order.CreatedAt.ToOffset(TimeSpan.FromHours(7));
        WriteCentered(stream, dots, local.ToString("dd/MM/yyyy - HH:mm", CultureInfo.InvariantCulture), bodySize, false, font);
        if (order.IsNextDay)
            WriteCentered(stream, dots, $"GIAO NGÀY: {order.DeliveryDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}", bodySize, true, font);

        WriteRule(stream, dots, dashed: false, thickness: 3);

        int totalItems = 0;
        for (int i = 0; i < order.Items.Count; i++)
        {
            OrderItem item = order.Items[i];
            totalItems += item.Quantity;
            WriteBlank(stream, dots, 4);
            WriteText(stream, dots, $"{item.Quantity} × {item.DishName}", dishSize, true, font);
            foreach (OrderItemAddon addon in item.Addons)
                WriteText(stream, dots, $"   + {addon.Quantity} × {addon.DishName} / suất", addonSize, false, font);
            if (i < order.Items.Count - 1)
                WriteRule(stream, dots, dashed: true, thickness: 1);
        }

        WriteRule(stream, dots, dashed: false, thickness: 3);
        if (!string.IsNullOrWhiteSpace(order.Note))
            WriteNoteBox(stream, dots, "GHI CHÚ KHÁCH", order.Note, noteSize, font);
        if (!string.IsNullOrWhiteSpace(order.InternalNote))
            WriteNoteBox(stream, dots, "NỘI BỘ", order.InternalNote, noteSize, font);

        WriteBlank(stream, dots, 4);
        WriteSummaryRow(stream, dots, "Tổng số món", totalItems.ToString(CultureInfo.InvariantCulture), Scale(dots, 22), true, font);
    }

    private static int Scale(int dots, int size80) => dots <= 384 ? Math.Max(14, (int)Math.Round(size80 * 0.78)) : size80;

    private static string Num(long value) => string.Format(_vnd, "{0:N0}", value);

    private static SKTypeface? LoadFont(string? path) => !string.IsNullOrEmpty(path) && File.Exists(path)
        ? SKTypeface.FromFile(path) : SKTypeface.FromFamilyName("sans-serif");

    private static SKFont CreateFont(SKTypeface? typeface, int size, bool bold) =>
        new(typeface ?? SKTypeface.Default, size) { Embolden = bold };

    private static void WriteBanner(Stream stream, int width, string text, int size, SKTypeface? typeface)
    {
        using SKFont font = CreateFont(typeface, size, true);
        using SKPaint ink = new() { Color = SKColors.White, IsAntialias = true };
        int height = size + 20;
        using SKBitmap bitmap = new(width, height);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(SKColors.Black);
        canvas.DrawText(text, width / 2f, size + 6, SKTextAlign.Center, font, ink);
        WriteBitmap(stream, bitmap);
    }

    private static void WriteCentered(Stream stream, int width, string text, int size, bool bold, SKTypeface? typeface)
    {
        using SKFont font = CreateFont(typeface, size, bold);
        using SKPaint ink = new() { Color = SKColors.Black, IsAntialias = true };
        int pad = width <= 384 ? 10 : 12;
        foreach (string line in Wrap(text, width - pad * 2, font))
        {
            int height = size + 10;
            using SKBitmap bitmap = new(width, height);
            using SKCanvas canvas = new(bitmap);
            canvas.Clear(SKColors.White);
            canvas.DrawText(line, width / 2f, size, SKTextAlign.Center, font, ink);
            WriteBitmap(stream, bitmap);
        }
    }

    private static void WriteMetaRow(Stream stream, int width, string label, string value, int size, SKTypeface? typeface)
    {
        using SKFont labelFont = CreateFont(typeface, size, false);
        using SKFont valueFont = CreateFont(typeface, size, false);
        using SKPaint ink = new() { Color = SKColors.Black, IsAntialias = true };
        int pad = width <= 384 ? 10 : 12;
        int valueX = (int)(width * 0.34f);
        int valueWidth = Math.Max(80, width - valueX - pad);
        List<string> lines = [.. Wrap(value, valueWidth, valueFont)];
        if (lines.Count == 0) lines.Add("");

        for (int i = 0; i < lines.Count; i++)
        {
            int height = size + 8;
            using SKBitmap bitmap = new(width, height);
            using SKCanvas canvas = new(bitmap);
            canvas.Clear(SKColors.White);
            if (i == 0) canvas.DrawText(label, pad, size, SKTextAlign.Left, labelFont, ink);
            canvas.DrawText(lines[i], valueX, size, SKTextAlign.Left, valueFont, ink);
            WriteBitmap(stream, bitmap);
        }
    }

    private static void WriteColumns(Stream stream, int width, string[] cells, int size, bool bold, SKTypeface? typeface)
    {
        using SKFont font = CreateFont(typeface, size, bold);
        using SKPaint ink = new() { Color = SKColors.Black, IsAntialias = true };
        int pad = width <= 384 ? 10 : 12;
        float[] rightEdges = [width * 0.23f, width * 0.54f, width * 0.70f, width - pad];
        int height = size + 10;
        using SKBitmap bitmap = new(width, height);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(SKColors.White);
        for (int i = 0; i < Math.Min(cells.Length, rightEdges.Length); i++)
            canvas.DrawText(cells[i], rightEdges[i], size, SKTextAlign.Right, font, ink);
        WriteBitmap(stream, bitmap);
    }

    private static void WriteSummaryRow(Stream stream, int width, string label, string value, int size, bool bold, SKTypeface? typeface)
    {
        using SKFont font = CreateFont(typeface, size, bold);
        using SKPaint ink = new() { Color = SKColors.Black, IsAntialias = true };
        int pad = width <= 384 ? 10 : 12;
        int height = size + 12;
        using SKBitmap bitmap = new(width, height);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(SKColors.White);
        canvas.DrawText(label, pad, size + 2, SKTextAlign.Left, font, ink);
        canvas.DrawText(value, width - pad, size + 2, SKTextAlign.Right, font, ink);
        WriteBitmap(stream, bitmap);
    }

    private static void WriteNoteBox(Stream stream, int width, string title, string content, int size, SKTypeface? typeface)
    {
        using SKFont titleFont = CreateFont(typeface, size, true);
        using SKFont bodyFont = CreateFont(typeface, size, true);
        using SKPaint ink = new() { Color = SKColors.Black, IsAntialias = true };
        int pad = width <= 384 ? 10 : 12;
        int barWidth = 6;
        int textX = pad + barWidth + 10;
        List<string> lines = [$"{title}: {content}"];
        List<string> wrapped = [.. lines.SelectMany(line => Wrap(line, width - textX - pad, bodyFont))];
        foreach (string line in wrapped)
        {
            int height = size + 12;
            using SKBitmap bitmap = new(width, height);
            using SKCanvas canvas = new(bitmap);
            canvas.Clear(SKColors.White);
            canvas.DrawRect(pad, 2, barWidth, height - 4, ink);
            canvas.DrawText(line, textX, size + 2, SKTextAlign.Left, bodyFont, ink);
            WriteBitmap(stream, bitmap);
        }
        WriteBlank(stream, width, 4);
    }

    private static void WriteRule(Stream stream, int width, bool dashed, int thickness)
    {
        int pad = width <= 384 ? 10 : 12;
        int height = 10 + thickness;
        int y = height / 2;
        using SKBitmap bitmap = new(width, height);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(SKColors.White);
        using SKPaint pen = new() { Color = SKColors.Black, StrokeWidth = thickness };
        if (dashed) pen.PathEffect = SKPathEffect.CreateDash([4, 4], 0);
        canvas.DrawLine(pad, y, width - pad, y, pen);
        WriteBitmap(stream, bitmap);
    }

    private static void WriteBlank(Stream stream, int width, int height)
    {
        using SKBitmap bitmap = new(width, height);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(SKColors.White);
        WriteBitmap(stream, bitmap);
    }

    private static void WriteText(Stream stream, int width, string text, int size, bool bold, SKTypeface? typeface)
    {
        using SKFont font = CreateFont(typeface, size, bold);
        using SKPaint ink = new() { Color = SKColors.Black, IsAntialias = true };
        int pad = width <= 384 ? 10 : 12;
        foreach (string line in Wrap(text, width - pad * 2, font))
        {
            int height = size + 10;
            using SKBitmap bitmap = new(width, height);
            using SKCanvas canvas = new(bitmap);
            canvas.Clear(SKColors.White);
            canvas.DrawText(line, pad, size, SKTextAlign.Left, font, ink);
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
