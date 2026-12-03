using System.Security.Cryptography;
using TicketFlow.Application.Abstractions;
using TicketFlow.Infrastructure.Idempotency;

namespace TicketFlow.Api.Common;

/// <summary>Endpoint metadata: the endpoint honours the Idempotency-Key header.</summary>
internal sealed class IdempotentMetadata;

internal static class IdempotencyExtensions
{
    /// <summary>
    /// Opt-in for state-changing endpoints of signed-in users: a client that lost the response (timeout, dropped
    /// connection) can send the same request with the same Idempotency-Key and gets the first response again,
    /// instead of e.g. a second reservation.
    /// </summary>
    public static RouteHandlerBuilder WithIdempotency(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new IdempotentMetadata());

    public static IApplicationBuilder UseIdempotency(this IApplicationBuilder app) => app.UseMiddleware<IdempotencyMiddleware>();
}

/// <summary>
/// Implements Idempotency-Key for endpoints marked with <see cref="IdempotencyExtensions.WithIdempotency"/>:
/// <list type="bullet">
/// <item>first request with a key: handled, and the response (status, body) stored for 24 hours,</item>
/// <item>same key, same request again: the stored response, with <c>Idempotent-Replayed: true</c>,</item>
/// <item>same key while the first is still running: 409; same key with a different request: 422,</item>
/// <item>server errors are not stored - the key is released, so the client may simply retry.</item>
/// </list>
/// Keys are per user. Requests without the header behave as before.
/// </summary>
internal sealed class IdempotencyMiddleware(RequestDelegate next)
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeader = "Idempotent-Replayed";
    private const int MaxBodyBytes = 64 * 1024;

    public async Task InvokeAsync(HttpContext context, IdempotencyStore store, ICurrentUser currentUser)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IdempotentMetadata>() is null
            || context.Request.Headers[HeaderName].FirstOrDefault() is not { } key
            || context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        if (key.Length is 0 or > IdempotencyStore.KeyMaxLength)
        {
            await Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Idempotency.InvalidKey",
                detail: $"{HeaderName} must be 1-{IdempotencyStore.KeyMaxLength} characters.").ExecuteAsync(context);
            return;
        }

        var ct = context.RequestAborted;
        var userId = currentUser.UserId;
        var (claim, stored) = await store.ClaimAsync(userId, key, await HashRequestAsync(context.Request, ct), ct);
        switch (claim)
        {
            case IdempotencyClaim.Completed:
                context.Response.StatusCode = stored!.StatusCode;
                context.Response.ContentType = stored.ContentType;
                if (stored.Location is not null)
                {
                    context.Response.Headers.Location = stored.Location; // a replayed 201 still points to the resource
                }

                context.Response.Headers[ReplayedHeader] = "true";
                await context.Response.Body.WriteAsync(stored.Body, ct);
                return;
            case IdempotencyClaim.InProgress:
                await Problem(context, StatusCodes.Status409Conflict, "Idempotency.InProgress",
                    "A request with this Idempotency-Key is still being processed. Retry in a moment.");
                return;
            case IdempotencyClaim.Mismatch:
                await Problem(context, StatusCodes.Status422UnprocessableEntity, "Idempotency.KeyReused",
                    "This Idempotency-Key was already used for a different request.");
                return;
        }

        // Claimed: run the endpoint with the response captured, then store it and pass it on.
        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next(context);
        }
        catch
        {
            await store.ReleaseAsync(userId, key, CancellationToken.None);
            throw;
        }
        finally
        {
            context.Response.Body = original;
        }

        if (context.Response.StatusCode >= 500)
        {
            await store.ReleaseAsync(userId, key, CancellationToken.None); // not a final answer - allow a retry
        }
        else
        {
            await store.CompleteAsync(userId, key,
                new StoredResponse(context.Response.StatusCode, context.Response.ContentType,
                    context.Response.Headers.Location.FirstOrDefault(), buffer.ToArray()), CancellationToken.None);
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(original, ct);
    }

    /// <summary>Method, path and body: the same key must come with the same request.</summary>
    private static async Task<string> HashRequestAsync(HttpRequest request, CancellationToken ct)
    {
        request.EnableBuffering(MaxBodyBytes);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes($"{request.Method} {request.Path}\n"));
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            hash.AppendData(chunk, 0, read);
        }

        request.Body.Position = 0; // the endpoint reads it again
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static Task Problem(HttpContext context, int status, string code, string detail) =>
        Results.Problem(statusCode: status, title: code, detail: detail,
            extensions: new Dictionary<string, object?> { ["code"] = code }).ExecuteAsync(context);
}
