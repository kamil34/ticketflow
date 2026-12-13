namespace TicketFlow.Api.Common;

/// <summary>
/// A closed tab or a reload cancels the request halfway, which is nobody's error. Without this the request log
/// reports it as a 500 with a stack trace and hides real failures. Must sit inside the request logging.
/// </summary>
internal static class ClientAborts
{
    public static IApplicationBuilder UseClientAborts(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
        });
}
