using System.Text.Json.Serialization;
using Bepthaymao.Api.Security;
using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Menu;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Endpoints.Menu;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CategoryInputRequest([property: JsonRequired] string Name, int SortOrder = 0, bool IsActive = true, IReadOnlyList<Guid>? AddonIds = null);

public static class CategoryEndpoints
{
    public static RouteGroupBuilder MapCategoryEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/menu/categories", async ([FromServices] ICategoryCatalog categories, CancellationToken token) =>
            TypedResults.Ok(await categories.ListAsync(null, token)))
            .WithName("getMenuCategories").WithTags("Menu").WithSummary("Danh mục đang hiển thị, gồm nhóm đồ ăn kèm")
            .WithDescription("Tên hiển thị không quyết định chức năng ăn kèm; dùng isAddon.")
            .AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Public);
        RouteGroupBuilder owner = v1.MapGroup("/owner/menu/categories").RequireAuthorization(PolicyNames.OwnerOnly).WithTags("Owner");
        owner.MapGet("", async ([FromServices] ICurrentUser actor, [FromServices] ICategoryCatalog categories, CancellationToken token) =>
            TypedResults.Ok(await categories.ListAsync(actor.OwnerId ?? throw new ForbiddenException(), token)))
            .WithName("listOwnerCategories").WithSummary("Danh mục của chuỗi, kể cả danh mục ẩn").WithDescription("Chỉ danh mục thuộc chuỗi được cấp quyền.").ProducesOwnerProblems();
        owner.MapPost("", async (CategoryInputRequest input, [FromServices] ICurrentUser actor, [FromServices] ICategoryCatalog categories, CancellationToken token) =>
        {
            MenuCategoryDto category = await categories.CreateAsync(actor.OwnerId ?? throw new ForbiddenException(), new(input.Name, input.SortOrder, input.IsActive, input.AddonIds), token);
            return TypedResults.Created($"/api/v1/owner/menu/categories/{category.Id}", category);
        }).WithName("createOwnerCategory").WithSummary("Thêm danh mục thường").WithDescription("Không tạo thêm danh mục đặc biệt qua API này.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(409);
        owner.MapPut("/{categoryId:guid}", async (Guid categoryId, CategoryInputRequest input, [FromServices] ICurrentUser actor,
            [FromServices] ICategoryCatalog categories, CancellationToken token) =>
            TypedResults.Ok(await categories.UpdateAsync(actor.OwnerId ?? throw new ForbiddenException(), categoryId, new(input.Name, input.SortOrder, input.IsActive, input.AddonIds), token)))
            .WithName("updateOwnerCategory").WithSummary("Sửa tên, thứ tự hoặc hiển thị danh mục").WithDescription("Không đổi chức năng nhóm ăn kèm khi đổi tên; không cho ẩn nhóm đặc biệt.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        owner.MapPost("/reorder", async Task<NoContent> (ReorderIdsRequest input, [FromServices] ICurrentUser actor,
            [FromServices] ICategoryCatalog categories, CancellationToken token) =>
        {
            await categories.ReorderAsync(actor.OwnerId ?? throw new ForbiddenException(), input.OrderedIds, token);
            return TypedResults.NoContent();
        }).WithName("reorderOwnerCategories").WithSummary("Cập nhật thứ tự danh mục").ProducesOwnerProblems();
        owner.MapDelete("/{categoryId:guid}", async Task<NoContent> (Guid categoryId, [FromServices] ICurrentUser actor,
            [FromServices] ICategoryCatalog categories, CancellationToken token) =>
        {
            await categories.DeleteAsync(actor.OwnerId ?? throw new ForbiddenException(), categoryId, token);
            return TypedResults.NoContent();
        }).WithName("deleteOwnerCategory").WithSummary("Xóa danh mục (xóa mềm)")
            .WithDescription("409 khi còn món thuộc danh mục; 400 với nhóm đồ ăn kèm.")
            .ProducesOwnerProblems().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        return v1;
    }
}
