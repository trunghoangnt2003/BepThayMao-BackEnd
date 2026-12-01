using System.Globalization;
using System.Text;
using Bepthaymao.Application.Abstractions.Errors;

using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Lists;

/// <summary>Một trang của danh sách admin.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public enum ExcelFormat { Text, Number, Money, DateTime, Date, YesNo }

/// <summary>Một cột hiển thị: dùng cho tìm kiếm <c>q</c> và cho file Excel.</summary>
public sealed record ListColumn<T>(string Header, Func<T, object?> Value, ExcelFormat Format = ExcelFormat.Text);

/// <summary>Tham số chung của mọi endpoint <c>/page</c> và <c>/export</c>.</summary>
public interface IListFilter
{
    int? Page { get; }
    int? PageSize { get; }
    string? Q { get; }
}

/// <summary>Danh sách không có bộ lọc riêng ngoài tìm kiếm.</summary>
public sealed record ListFilter([FromQuery(Name = "page")] int? Page, [FromQuery(Name = "pageSize")] int? PageSize, [FromQuery(Name = "q")] string? Q) : IListFilter;

internal static class AdminList
{
    public static readonly int[] PageSizes = [10, 20, 50, 100];
    public const int DefaultPageSize = 20;
    public const int ExportLimit = 10_000;

    public static PagedResult<T> ToPage<T>(IReadOnlyList<T> rows, IListFilter filter)
    {
        (int page, int size) = Window(filter);
        return new([.. rows.Skip((page - 1) * size).Take(size)], page, size, rows.Count);
    }

    /// <summary>Trang (từ 1) và số dòng đã kiểm; số dòng ngoài 10/20/50/100 trả 400.</summary>
    public static (int Page, int Size) Window(IListFilter filter)
    {
        int size = filter.PageSize ?? DefaultPageSize;
        if (!PageSizes.Contains(size))
            throw new ValidationException(new Dictionary<string, string[]> { ["pageSize"] = ["Chỉ nhận 10, 20, 50 hoặc 100 dòng mỗi trang."] });
        return (Math.Clamp(filter.Page ?? 1, 1, 100_000), size);
    }

    /// <summary>Tìm không phân biệt hoa thường và dấu tiếng Việt trên mọi cột hiển thị.</summary>
    public static List<T> Search<T>(IEnumerable<T> rows, string? q, IReadOnlyList<ListColumn<T>> columns)
    {
        if (string.IsNullOrWhiteSpace(q)) return [.. rows];
        string needle = Fold(q.Trim());
        return [.. rows.Where(row => columns.Any(column => Fold(Text(column.Value(row))).Contains(needle, StringComparison.Ordinal)))];
    }

    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    internal static string Fold(string value)
    {
        StringBuilder builder = new(value.Length);
        foreach (char c in value.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(c));
        return builder.ToString();
    }
}
