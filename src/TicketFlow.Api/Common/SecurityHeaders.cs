namespace TicketFlow.Api.Common;

/// <summary>
/// Security headers for the API. Its responses are JSON (and the SignalR hub), never pages, so the policy is the
/// strictest one: nothing may load, nothing may frame it. The interactive API docs (/scalar, /openapi - Development
/// only) are HTML with their own scripts, so they're left alone. The web app gets its own headers from nginx.
/// </summary>
internal static class SecurityHeaders
{
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";

                var path = context.Request.Path;
                if (!path.StartsWithSegments("/scalar") && !path.StartsWithSegments("/openapi"))
                {
                    headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
                    headers.XFrameOptions = "DENY"; // for browsers that predate frame-ancestors
                }

                return Task.CompletedTask;
            });

            await next(context);
        });
}
