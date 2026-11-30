using Microsoft.Extensions.Options;
using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Application.Payments;

namespace TicketFlow.Api.Endpoints;

internal static class PaymentEndpoints
{
    /// <summary>Stripe sends small JSON events; anything much bigger is not from Stripe.</summary>
    private const int MaxWebhookBytes = 256 * 1024;

    public sealed record PaymentConfigDto(PaymentProvider Provider);

    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/payments/config", (IOptions<PaymentOptions> options) =>
                TypedResults.Ok(new PaymentConfigDto(options.Value.Provider)))
            .WithTags("Payments")
            .WithSummary("Which payment flow the web app should use (Simulated: confirm directly, Stripe: checkout page)");

        app.MapPost("/api/reservations/{reservationId:guid}/checkout", async (
                Guid reservationId,
                ICommandHandler<StartCheckoutCommand, CheckoutDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(new StartCheckoutCommand(reservationId), ct)).Match(c => TypedResults.Ok(c)))
            .WithTags("Payments")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.Reservations)
            .Produces<CheckoutDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .WithSummary("Start the Stripe checkout for a pending reservation and get the URL to redirect to");

        // Called by Stripe, not by users: no auth, the signature is the authentication.
        app.MapPost("/api/payments/stripe/webhook", async (
                HttpRequest request,
                IPaymentWebhookParser parser,
                ICommandHandler<CompletePaymentCommand, PaymentOutcome> handler,
                CancellationToken ct) =>
            {
                if (request.ContentLength > MaxWebhookBytes)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }

                // The signature covers the exact bytes Stripe sent, so read the raw body - never re-serialize it.
                using var reader = new StreamReader(request.Body);
                var payload = await reader.ReadToEndAsync(ct);
                if (!parser.TryRead(payload, request.Headers["Stripe-Signature"], out var completed))
                {
                    return Results.BadRequest();
                }

                if (completed is null)
                {
                    return Results.Ok(); // acknowledged, nothing to do
                }

                // Any non-2xx answer makes Stripe retry later, which is what we want after a lost race.
                return (await handler.Handle(new CompletePaymentCommand(completed), ct)).Match(_ => Results.Ok());
            })
            .WithTags("Payments")
            .AllowAnonymous()
            .ExcludeFromDescription();

        return app;
    }
}
