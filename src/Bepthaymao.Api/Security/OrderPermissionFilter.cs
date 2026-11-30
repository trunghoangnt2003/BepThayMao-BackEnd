using Bepthaymao.Api.Endpoints.Orders;
using Bepthaymao.Domain.Orders;

namespace Bepthaymao.Api.Security;

internal sealed class OrderPermissionFilter : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ChangeOrderStatusRequest? change = context.Arguments.OfType<ChangeOrderStatusRequest>().FirstOrDefault();
        string permission = change?.To == OrderStatus.Cancelled ? "orders.cancel" : "orders.process";
        if (RequestStaffAccess.Read(context.HttpContext)?.Access.Permissions.Contains(permission, StringComparer.Ordinal) != true)
            return ValueTask.FromResult<object?>(Results.Forbid());
        return next(context);
    }
}
