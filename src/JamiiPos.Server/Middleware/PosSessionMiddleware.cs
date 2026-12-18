using System.Net.Http.Headers;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Server.Security;
using Microsoft.AspNetCore.Mvc;

namespace JamiiPos.Server.Middleware;

public sealed class PosSessionMiddleware(
    RequestDelegate next,
    PosSessionStore sessions)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (IsPublicEndpoint(context.Request.Path))
        {
            await next(context);
            return;
        }

        if (!AuthenticationHeaderValue.TryParse(
                context.Request.Headers.Authorization,
                out var authorization)
            || !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(authorization.Parameter)
            || !sessions.TryGetUser(authorization.Parameter, out var user))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Sign-in required",
                Detail = "Sign in again to continue.",
                Instance = context.Request.Path
            });
            return;
        }

        context.Items[typeof(PosUser)] = user;
        context.Items["PosAccessToken"] = authorization.Parameter;
        await next(context);
    }

    private static bool IsPublicEndpoint(PathString path) =>
        path == "/health"
        || path == "/api/session/status"
        || path == "/api/session/login"
        || path == "/openapi/v1.json";
}
