using Microsoft.AspNetCore.Diagnostics;

namespace TicketFlow.Api.Common;

/// <summary>Last-resort handler: logs the exception and returns a generic 500 without leaking internals.</summary>
internal sealed class GlobalExceptionHandler(IProblemDetailsService problemDetails, ILogger<GlobalExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // The endpoint (e.g. "HTTP: GET /api/events/{eventId:guid}"), not the request line: method and path come from
        // the client and could carry forged lines into the log; the endpoint name is ours and groups the same failures.
        var endpoint = httpContext.GetEndpoint()?.DisplayName ?? "(no endpoint)";
        logger.LogError(exception, "Unhandled exception in {Endpoint}", endpoint);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Title = "Server.Error",
                Detail = "An unexpected error occurred.",
                Status = StatusCodes.Status500InternalServerError,
            },
        });
    }
}
