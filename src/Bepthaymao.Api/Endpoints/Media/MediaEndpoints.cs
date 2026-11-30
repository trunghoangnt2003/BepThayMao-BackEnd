using System.Text.Json.Serialization;
using Bepthaymao.Api.Endpoints.Menu;
using Bepthaymao.Api.Security;
using Bepthaymao.Application.Abstractions.Messaging;
using Bepthaymao.Application.Media;
using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Endpoints.Media;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PresignUploadRequest([property: JsonRequired] string ContentType);

internal static class MediaEndpoints
{
    public static RouteGroupBuilder MapMediaEndpoints(this RouteGroupBuilder v1)
    {
        RouteGroupBuilder owner = v1.MapGroup("/owner/media").WithTags("Owner").RequireAuthorization(PolicyNames.OwnerOnly);
        owner.MapPost("/uploads", async (PresignUploadRequest request,
            [FromServices] ICommandHandler<PresignMediaUploadCommand, PresignedUploadDto> handler, CancellationToken cancellationToken) =>
            TypedResults.Ok(await handler.Handle(new(request.ContentType), cancellationToken)))
            .WithName("presignMediaUpload").WithSummary("Xin presigned POST để tải ảnh lên kho tạm (JPEG, PNG, WebP, tối đa 2 MB)")
            .WithDescription("Trình duyệt POST tệp thẳng lên uploadUrl kèm fields; ảnh chỉ thành công khai khi lưu món/banner với imageUploadKey.")
            .RequireRateLimiting(RateLimitPolicies.Public)
            .ProducesOwnerProblems().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return v1;
    }
}
