using Bepthaymao.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bepthaymao.Integration.Tests.Security;

public sealed class AnonymousAllowlistTests
{
    // Phase 2 (hợp đồng 1.1.0): thực đơn, nội dung quán, chọn cơ sở, đặt/tra/hủy đơn là công khai, có rate limit Public.
    private static readonly string[] _expected = ["receiveSepayWebhook", "receiveTelegramWebhook", "login", "refreshToken", "logout", "listPublicBranches", "getMenu", "getMenuCategories", "getMenuDish", "getShopContent",
        "getShopLegal", "getShopPolicy", "getBranchOptions", "createOrder", "getOrder", "grantOrderAccess", "cancelOrder", "/health/live", "/health/ready",
        "/openapi/{documentName}.json", "/api/hubs/order", "/api/hubs/order/negotiate",
        // Cầu nối máy in: không có tài khoản, xác thực bằng mã thiết bị riêng từng cơ sở (X-Printer-Key, lưu SHA-256,
        // so sánh thời gian hằng), rate limit Public; mỗi lệnh in chỉ claim một lần.
        "claimPrinterJob", "acknowledgePrinterJob"];
    [Fact]
    public async Task AnonymousEndpointsAreExactlyTheReviewedAllowlist()
    {
        await using ApiFactory factory = new();
        using HttpClient client = factory.CreateClient();
        EndpointDataSource source = factory.Services.GetRequiredService<EndpointDataSource>();
        string[] anonymous = source.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(endpoint => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? endpoint.RoutePattern.RawText!)
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(_expected.Order(StringComparer.Ordinal), anonymous);
    }
}
