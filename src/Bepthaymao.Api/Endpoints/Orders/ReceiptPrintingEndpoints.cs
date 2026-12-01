using System.Text.Json.Serialization;
using Bepthaymao.Api.Security;
using Bepthaymao.Application.Orders;
using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Endpoints.Orders;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QueueReceiptRequest([property: JsonRequired] ReceiptCopy Copy);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AcknowledgeReceiptRequest([property: JsonRequired] bool Sent);

internal static class ReceiptPrintingEndpoints
{
    public static RouteGroupBuilder MapReceiptPrintingEndpoints(this RouteGroupBuilder v1)
    {
        RouteGroupBuilder settings = v1.MapGroup("/owner/branches/{branchId:guid}/printer")
            .WithTags("Owner").RequireAuthorization(PolicyNames.OwnerOnly);
        settings.MapGet("", async (Guid branchId, IReceiptPrinting store, CancellationToken token) =>
            TypedResults.Ok(await store.GetAsync(branchId, token))).WithName("getBranchPrinter");
        settings.MapPut("", async (Guid branchId, ReceiptPrinterSettings input, IReceiptPrinting store, CancellationToken token) =>
            TypedResults.Ok(await store.SaveAsync(branchId, input, token))).WithName("saveBranchPrinter");
        settings.MapPost("/key", async (Guid branchId, IReceiptPrinting store, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await store.RotateKeyAsync(branchId, token));
        }).WithName("rotateBranchPrinterKey");
        settings.MapPost("/test", async (Guid branchId, IReceiptPrinting store, CancellationToken token) =>
        {
            await store.QueueTestAsync(branchId, token);
            return TypedResults.NoContent();
        }).WithName("testBranchPrinter");
        settings.MapGet("/preview", async (Guid branchId, int? width, ReceiptCopy? copy, IReceiptPrinting store, CancellationToken token) =>
            TypedResults.File(await store.PreviewAsync(branchId, width ?? 80, copy ?? ReceiptCopy.Both, token), "image/png"))
            .WithName("previewBranchPrinter").WithSummary("Xem trước phiếu ESC/POS (ảnh PNG) với đơn mẫu")
            .WithDescription("Ảnh dựng từ chính chuỗi ESC/POS gửi máy in; width 58 hoặc 80 (mặc định 80), copy Customer, Kitchen hoặc Both (mặc định Both).")
            .Produces<Stream>(StatusCodes.Status200OK, "image/png");
        v1.MapGet("/owner/printing/bridge", (IConfiguration configuration) =>
        {
            string? path = configuration["Receipts:BridgePackagePath"];
            return path is not null && Path.IsPathFullyQualified(path) && File.Exists(path)
                ? Results.File(path, "application/zip", "BepThayMao-PrinterBridge.zip") : Results.NotFound();
        }).WithName("downloadPrinterBridge").WithTags("Owner").RequireAuthorization(PolicyNames.OwnerOnly)
            .Produces(StatusCodes.Status200OK, contentType: "application/zip").ProducesProblem(StatusCodes.Status404NotFound);
        v1.MapPost("/owner/orders/{orderId:guid}/print", QueueOrderAsync)
            .WithName("queueOwnerReceipt").WithTags("Owner").RequireAuthorization(PolicyNames.OwnerOnly);
        v1.MapPost("/manager/orders/{orderId:guid}/print", QueueOrderAsync)
            .WithName("queueManagerReceipt").WithTags("Manager").RequireAuthorization(PolicyNames.ManagerOnly);
        v1.MapGet("/owner/orders/{orderId:guid}/receipt-lookup", ReadLookupAsync)
            .WithName("getOwnerReceiptLookup").WithTags("Owner").RequireAuthorization(PolicyNames.OwnerOnly);
        v1.MapGet("/manager/orders/{orderId:guid}/receipt-lookup", ReadLookupAsync)
            .WithName("getManagerReceiptLookup").WithTags("Manager").RequireAuthorization(PolicyNames.ManagerOnly);
        RouteGroupBuilder device = v1.MapGroup("/printing/devices/{branchId:guid}").AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Public).ExcludeFromDescription();
        device.MapPost("/claim", async (Guid branchId, [FromHeader(Name = "X-Printer-Key")] string? key,
            IReceiptPrinting store, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            ReceiptPrintPacket? job = await store.ClaimAsync(branchId, key ?? "", token);
            return job is null ? Results.NoContent() : Results.Ok(job);
        }).WithName("claimPrinterJob");
        device.MapPut("/jobs/{jobId:guid}", async (Guid branchId, Guid jobId, AcknowledgeReceiptRequest input,
            [FromHeader(Name = "X-Printer-Key")] string? key, IReceiptPrinting store, CancellationToken token) =>
        {
            await store.AcknowledgeAsync(branchId, key ?? "", jobId, input.Sent, token);
            return TypedResults.NoContent();
        }).WithName("acknowledgePrinterJob");
        return v1;
    }

    private static async Task<Microsoft.AspNetCore.Http.HttpResults.Ok<ReceiptLookupQr>> ReadLookupAsync(Guid orderId,
        IReceiptPrinting store, CancellationToken token) => TypedResults.Ok(await store.GetLookupQrAsync(orderId, token));

    private static async Task<Microsoft.AspNetCore.Http.HttpResults.NoContent> QueueOrderAsync(Guid orderId, QueueReceiptRequest input,
        IReceiptPrinting store, CancellationToken token)
    {
        await store.QueueOrderAsync(orderId, input.Copy, token);
        return TypedResults.NoContent();
    }
}
