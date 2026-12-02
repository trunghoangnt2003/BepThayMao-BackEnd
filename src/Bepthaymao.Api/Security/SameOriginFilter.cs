using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Security;

internal sealed class SameOriginFilter(IConfiguration configuration, IProblemDetailsService problems) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpRequest request = context.HttpContext.Request;
        if (request.Headers.TryGetValue("Origin", out var origins))
        {
            string? origin = origins.Count == 1 ? origins[0] : null;
            string selfOrigin = $"{request.Scheme}://{request.Host}";
            bool allowed = origin is not null && (
                string.Equals(origin, selfOrigin, StringComparison.OrdinalIgnoreCase)
                || (configuration.GetSection("Auth:AllowedOrigins").Get<string[]>() ?? [])
                    .Contains(origin, StringComparer.Ordinal));
            if (!allowed)
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
                await problems.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails = new ProblemDetails { Status = StatusCodes.Status403Forbidden, Title = "Forbidden origin." },
                });
                return Results.Empty;
            }
        }
        return await next(context);
    }
}
