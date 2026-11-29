using System.Text.Json.Serialization;
using Bepthaymao.Api.Security;
using Bepthaymao.Application.Telegram;
using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Endpoints.Telegram;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinkBranchTelegramBody([property: JsonRequired] long ChatId);

public static class TelegramAdminEndpoints
{
    public static RouteGroupBuilder MapTelegramAdminEndpoints(this RouteGroupBuilder v1)
    {
        RouteGroupBuilder owner = v1.MapGroup("/owner").WithTags("Owner").RequireAuthorization(PolicyNames.OwnerOnly);

        owner.MapGet("/telegram/connections", async ([FromServices] ITelegramAdmin admin, CancellationToken token) =>
            Results.Ok(await admin.ListConnectionsAsync(token)))
            .WithName("listTelegramConnections").WithSummary("Cơ sở, group Telegram, trạng thái và lỗi gần nhất")
            .WithDescription("Chỉ trả cơ sở của Owner đang đăng nhập, kèm trạng thái kết nối và mô tả lỗi đã làm sạch (không chứa token).")
            .Produces<IReadOnlyList<TelegramConnectionDto>>().ProducesProblem(401).ProducesProblem(403);

        owner.MapGet("/telegram/discovered-chats", async ([FromServices] ITelegramAdmin admin, CancellationToken token) =>
            Results.Ok(await admin.ListDiscoveredChatsAsync(token)))
            .WithName("listTelegramDiscoveredChats").WithSummary("Group đã thêm bot, chờ liên kết với cơ sở")
            .WithDescription("Group bot đã được thêm vào và chưa gán cho cơ sở nào; Owner chọn một group để liên kết.")
            .Produces<IReadOnlyList<DiscoveredChatDto>>().ProducesProblem(401).ProducesProblem(403);

        owner.MapPut("/branches/{branchId:guid}/telegram", async (Guid branchId, LinkBranchTelegramBody body,
            [FromServices] ITelegramAdmin admin, CancellationToken token) =>
            Results.Ok(await admin.LinkBranchAsync(branchId, body.ChatId, token)))
            .WithName("linkBranchTelegram").WithSummary("Liên kết group Telegram với cơ sở (chọn từ danh sách chờ)")
            .WithDescription("Group phải nằm trong danh sách chờ và chưa gắn cơ sở khác; liên kết xong thì bật nút Nhận/Hủy cho cơ sở.")
            .Produces<TelegramConnectionDto>().ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);

        owner.MapDelete("/branches/{branchId:guid}/telegram", async (Guid branchId, [FromServices] ITelegramAdmin admin, CancellationToken token) =>
        {
            await admin.UnlinkBranchAsync(branchId, token);
            return Results.NoContent();
        }).WithName("unlinkBranchTelegram").WithSummary("Ngắt liên kết group Telegram của cơ sở")
            .WithDescription("Tắt thông báo Telegram của cơ sở; đơn vẫn xử lý được trên Web Admin.")
            .Produces(204).ProducesProblem(401).ProducesProblem(403).ProducesProblem(404);

        owner.MapPost("/branches/{branchId:guid}/telegram/test", async (Guid branchId, [FromServices] ITelegramAdmin admin, CancellationToken token) =>
        {
            await admin.RequestTestMessageAsync(branchId, token);
            return Results.Accepted();
        }).WithName("testBranchTelegram").WithSummary("Gửi tin thử tới group của cơ sở")
            .WithDescription("Ghi yêu cầu vào outbox; Worker gửi và cập nhật trạng thái kết nối.")
            .Produces(202).ProducesProblem(401).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);

        owner.MapGet("/telegram/users", async ([FromServices] ITelegramAdmin admin, CancellationToken token) =>
            Results.Ok(await admin.ListLinkedUsersAsync(token)))
            .WithName("listTelegramLinkedUsers").WithSummary("Tài khoản đã liên kết Telegram trong các cơ sở của Owner")
            .WithDescription("Gồm Owner và Manager thuộc các cơ sở của Owner đang đăng nhập; không trả Telegram User ID.")
            .Produces<IReadOnlyList<TelegramLinkedUserDto>>().ProducesProblem(401).ProducesProblem(403);

        owner.MapDelete("/telegram/users/{userId:guid}", async (Guid userId, [FromServices] ITelegramAdmin admin, CancellationToken token) =>
        {
            await admin.UnlinkUserAsync(userId, token);
            return Results.NoContent();
        }).WithName("unlinkTelegramUser").WithSummary("Gỡ liên kết Telegram của một tài khoản thuộc cơ sở mình")
            .WithDescription("Tài khoản ngoài phạm vi Owner nhận 404.")
            .Produces(204).ProducesProblem(401).ProducesProblem(403).ProducesProblem(404);

        RouteGroupBuilder me = v1.MapGroup("/me/telegram").WithTags("Telegram").RequireAuthorization(PolicyNames.StaffOnly);

        me.MapPost("/link-code", async ([FromServices] ITelegramAdmin admin, CancellationToken token) =>
            Results.Ok(await admin.CreateLinkCodeAsync(token)))
            .WithName("createTelegramLinkCode").WithSummary("Tạo mã liên kết một lần (10 phút) và deep link tới bot")
            .WithDescription("Mã mới vô hiệu mã chưa dùng cũ của cùng tài khoản; chỉ lưu hash.")
            .Produces<TelegramLinkCodeDto>().ProducesProblem(401).ProducesProblem(403);

        me.MapGet("/link", async ([FromServices] ITelegramAdmin admin, CancellationToken token) =>
            Results.Ok(await admin.GetMyLinkAsync(token)))
            .WithName("getMyTelegramLink").WithSummary("Trạng thái liên kết Telegram của tôi")
            .WithDescription("Cho biết tài khoản đang đăng nhập đã liên kết Telegram chưa.")
            .Produces<TelegramLinkStatusDto>().ProducesProblem(401).ProducesProblem(403);

        me.MapDelete("/link", async ([FromServices] ITelegramAdmin admin, CancellationToken token) =>
        {
            await admin.UnlinkMineAsync(token);
            return Results.NoContent();
        }).WithName("unlinkMyTelegram").WithSummary("Hủy liên kết Telegram của tôi")
            .WithDescription("Hủy liên kết và mã liên kết chưa dùng của tài khoản đang đăng nhập.")
            .Produces(204).ProducesProblem(401).ProducesProblem(403);

        return v1;
    }
}
