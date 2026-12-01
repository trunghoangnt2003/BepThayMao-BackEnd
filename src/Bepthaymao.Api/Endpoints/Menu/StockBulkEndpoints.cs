using System.Text.Json.Serialization;
using Bepthaymao.Api.Security;
using Bepthaymao.Application.Abstractions.Messaging;
using Bepthaymao.Application.Menu;
using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Endpoints.Menu;

/// <summary>dishIds rỗng và categoryId null: mọi món của cơ sở. reenable chỉ dùng khi tắt.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BulkAvailabilityRequest([property: JsonRequired] bool IsAvailable, IReadOnlyList<Guid>? DishIds = null,
    Guid? CategoryId = null, ReenableMode Reenable = ReenableMode.None, DateTimeOffset? ReenableAt = null)
{
    internal SetDishesAvailabilityCommand ToCommand(Guid? branchId) => new(branchId, DishIds, CategoryId, IsAvailable, Reenable, ReenableAt);
}

internal static class StockBulkEndpoints
{
    public static RouteGroupBuilder MapStockBulkEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGroup("/owner").WithTags("Owner").RequireAuthorization(PolicyNames.OwnerOnly)
            .MapPost("/branches/{branchId:guid}/dishes/availability", async (Guid branchId, BulkAvailabilityRequest request,
                [FromServices] ICommandHandler<SetDishesAvailabilityCommand, BulkAvailabilityResult> handler, CancellationToken token) =>
                TypedResults.Ok(await handler.Handle(request.ToCommand(branchId), token)))
            .WithName("setOwnerDishesAvailability").WithSummary("Bật/tắt còn món hàng loạt ở một cơ sở của mình")
            .WithDescription("Theo danh sách món, theo nhóm món, hoặc toàn bộ; tắt có thể hẹn tự bật lại lúc mở cửa lần tới hoặc tại một mốc giờ.")
            .ProducesOwnerProblems().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        v1.MapGroup("/manager").WithTags("Manager").RequireAuthorization(PolicyNames.ManagerOnly)
            .MapPost("/dishes/availability", async (BulkAvailabilityRequest request,
                [FromServices] ICommandHandler<SetDishesAvailabilityCommand, BulkAvailabilityResult> handler, CancellationToken token) =>
                TypedResults.Ok(await handler.Handle(request.ToCommand(null), token)))
            .WithName("setManagerDishesAvailability").WithSummary("Bật/tắt còn món hàng loạt ở cơ sở mình")
            .WithDescription("Như route Owner, cơ sở là cơ sở đang làm việc.")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        return v1;
    }
}
