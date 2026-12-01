using Bepthaymao.Application.Orders;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Bepthaymao.Api.Lists;

/// <summary>Nạp toàn bộ dòng (đã lọc theo bộ lọc riêng) của một danh sách admin.</summary>
internal delegate Task<IEnumerable<T>> ListLoader<T, in TFilter>(TFilter filter, IServiceProvider services, CancellationToken cancellationToken);

/// <summary>Nạp một cửa sổ dòng đã lọc và tìm ở DB, kèm tổng số dòng khớp.</summary>
internal delegate Task<(IReadOnlyList<T> Items, int Total)> PagedListLoader<T, in TFilter>(TFilter filter, int skip, int take,
    IServiceProvider services, CancellationToken cancellationToken);

internal static class AdminListEndpoints
{
    /// <summary>
    /// Thêm <c>{path}/page</c> và <c>{path}/export</c> cạnh endpoint danh sách cũ (không sửa endpoint cũ).
    /// Quyền thừa kế từ <paramref name="group"/>.
    /// </summary>
    // shortcut: lọc và cắt trang trong bộ nhớ trên danh sách của một Owner (vài trăm dòng); chuyển xuống truy vấn DB khi danh sách vượt vài nghìn dòng.
    public static RouteGroupBuilder MapAdminList<T, TFilter>(this RouteGroupBuilder group, string path, string name, string title,
        IReadOnlyList<ListColumn<T>> columns, ListLoader<T, TFilter> load) where TFilter : IListFilter
    {
        group.MapGet($"{path}/page", async ([AsParameters] TFilter filter, HttpContext http, CancellationToken cancellationToken) =>
            TypedResults.Ok(AdminList.ToPage(AdminList.Search(await load(filter, http.RequestServices, cancellationToken), filter.Q, columns), filter)))
            .WithName($"{name}Page").WithSummary($"{title}: một trang (tìm kiếm, lọc, 10/20/50/100 dòng)")
            .WithDescription("q tìm trên mọi cột hiển thị, không phân biệt hoa thường và dấu; pageSize khác 10, 20, 50, 100 trả 400.")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet($"{path}/export", async ([AsParameters] TFilter filter, HttpContext http, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            List<T> rows = AdminList.Search(await load(filter, http.RequestServices, cancellationToken), filter.Q, columns);
            return File(name, title, columns, [.. rows.Take(AdminList.ExportLimit)], clock.GetUtcNow());
        }).WithName($"{name}Export").WithSummary($"{title}: xuất Excel theo bộ lọc hiện tại")
            .WithDescription($"Cùng bộ lọc với /page, bỏ qua page và pageSize; tối đa {AdminList.ExportLimit} dòng.")
            .Produces<Stream>(StatusCodes.Status200OK, ExcelExport.ContentType)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);
        return group;
    }

    /// <summary>Như <see cref="MapAdminList{T, TFilter}"/> nhưng lọc, tìm và cắt trang ở DB (danh sách lớn như đơn hàng).</summary>
    public static RouteGroupBuilder MapPagedAdminList<T, TFilter>(this RouteGroupBuilder group, string path, string name, string title,
        IReadOnlyList<ListColumn<T>> columns, PagedListLoader<T, TFilter> load) where TFilter : IListFilter
    {
        group.MapGet($"{path}/page", async ([AsParameters] TFilter filter, HttpContext http, CancellationToken cancellationToken) =>
        {
            (int page, int size) = AdminList.Window(filter);
            (IReadOnlyList<T> items, int total) = await load(filter, (page - 1) * size, size, http.RequestServices, cancellationToken);
            return TypedResults.Ok(new PagedResult<T>(items, page, size, total));
        }).WithName($"{name}Page").WithSummary($"{title}: một trang (tìm kiếm, lọc, 10/20/50/100 dòng)")
            .WithDescription("pageSize khác 10, 20, 50, 100 trả 400.")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        group.MapGet($"{path}/export", async ([AsParameters] TFilter filter, HttpContext http, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            (IReadOnlyList<T> rows, _) = await load(filter, 0, AdminList.ExportLimit, http.RequestServices, cancellationToken);
            return File(name, title, columns, rows, clock.GetUtcNow());
        }).WithName($"{name}Export").WithSummary($"{title}: xuất Excel theo bộ lọc hiện tại")
            .WithDescription($"Cùng bộ lọc với /page, bỏ qua page và pageSize; tối đa {AdminList.ExportLimit} dòng.")
            .Produces<Stream>(StatusCodes.Status200OK, ExcelExport.ContentType)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);
        return group;
    }

    private static FileContentHttpResult File<T>(string name, string title, IReadOnlyList<ListColumn<T>> columns, IReadOnlyList<T> rows,
        DateTimeOffset now) =>
        TypedResults.File(ExcelExport.Build(title, columns, rows, now), ExcelExport.ContentType,
            $"{(name.StartsWith("list", StringComparison.Ordinal) ? name[4..] : name)}-{OpeningHours.ToLocal(now):yyyyMMdd-HHmm}.xlsx");
}
