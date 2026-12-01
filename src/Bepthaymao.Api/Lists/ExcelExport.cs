using Bepthaymao.Application.Orders;
using ClosedXML.Excel;

namespace Bepthaymao.Api.Lists;

/// <summary>Sinh file .xlsx chuẩn: tiêu đề, thời điểm xuất, header màu thương hiệu, cố định header, AutoFilter, định dạng tiền và ngày.</summary>
internal static class ExcelExport
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const int _headerRow = 4;
    private const double _maxWidth = 60;
    private static readonly XLColor _brand = XLColor.FromHtml("#9A3412");
    private static readonly XLColor _band = XLColor.FromHtml("#FFF7ED");
    private static readonly XLColor _line = XLColor.FromHtml("#E7E5E4");

    public static byte[] Build<T>(string title, IReadOnlyList<ListColumn<T>> columns, IReadOnlyList<T> rows, DateTimeOffset now)
    {
        using XLWorkbook book = new();
        IXLWorksheet sheet = book.Worksheets.Add(title.Length > 31 ? title[..31] : title);
        int last = columns.Count;

        sheet.Cell(1, 1).Value = title;
        sheet.Range(1, 1, 1, last).Merge().Style.Font.SetBold().Font.SetFontSize(16).Font.SetFontColor(_brand);
        DateTime local = OpeningHours.ToLocal(now).DateTime;
        sheet.Cell(2, 1).Value = $"Xuất lúc {local:dd/MM/yyyy HH:mm}, {rows.Count} dòng";
        sheet.Range(2, 1, 2, last).Merge().Style.Font.SetItalic().Font.SetFontColor(XLColor.FromHtml("#57534E"));

        for (int c = 0; c < last; c++)
            sheet.Cell(_headerRow, c + 1).Value = columns[c].Header;
        IXLRange header = sheet.Range(_headerRow, 1, _headerRow, last);
        header.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(_brand)
            .Alignment.SetVertical(XLAlignmentVerticalValues.Center);
        sheet.Row(_headerRow).Height = 22;

        for (int r = 0; r < rows.Count; r++)
            for (int c = 0; c < last; c++)
                Write(sheet.Cell(_headerRow + 1 + r, c + 1), columns[c], rows[r]);

        int end = _headerRow + Math.Max(rows.Count, 1);
        IXLRange table = sheet.Range(_headerRow, 1, end, last);
        table.Style.Border.SetOutsideBorder(XLBorderStyleValues.Thin).Border.SetInsideBorder(XLBorderStyleValues.Thin)
            .Border.SetOutsideBorderColor(_line).Border.SetInsideBorderColor(_line);
        for (int r = _headerRow + 2; r <= _headerRow + rows.Count; r += 2)
            sheet.Range(r, 1, r, last).Style.Fill.SetBackgroundColor(_band);
        table.SetAutoFilter();
        sheet.SheetView.FreezeRows(_headerRow);

        for (int c = 1; c <= last; c++)
        {
            IXLColumn column = sheet.Column(c);
            column.AdjustToContents(_headerRow, end);
            column.Width = Math.Min(_maxWidth, column.Width + 2);
        }
        sheet.PageSetup.SetPageOrientation(XLPageOrientation.Landscape).SetPagesWide(1).SetPagesTall(0);
        sheet.PageSetup.SetRowsToRepeatAtTop(_headerRow, _headerRow);

        using MemoryStream stream = new();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    private static void Write<T>(IXLCell cell, ListColumn<T> column, T row)
    {
        object? value = column.Value(row);
        switch (value)
        {
            case null:
                return;
            case bool flag:
                cell.Value = flag ? "Có" : "Không";
                cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
                return;
            case DateTimeOffset at:
                cell.Value = OpeningHours.ToLocal(at).DateTime;
                cell.Style.NumberFormat.Format = column.Format == ExcelFormat.Date ? "dd/MM/yyyy" : "dd/MM/yyyy HH:mm";
                return;
            case DateOnly day:
                cell.Value = day.ToDateTime(TimeOnly.MinValue);
                cell.Style.NumberFormat.Format = "dd/MM/yyyy";
                return;
            case int or long or double or decimal:
                cell.Value = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
                cell.Style.NumberFormat.Format = column.Format == ExcelFormat.Money ? "#,##0 \"₫\"" : "#,##0";
                return;
            default:
                cell.Value = value.ToString();
                cell.Style.Alignment.SetWrapText(false);
                return;
        }
    }
}
