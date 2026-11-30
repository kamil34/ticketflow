using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using Stripe;
using Stripe.Checkout;
using TicketFlow.Application.Abstractions;

namespace TicketFlow.Infrastructure.Payments;

public sealed class StripeOptions
{
    public const string SectionName = "Payments:Stripe";

    /// <summary>sk_test_... is enough for the whole flow. API and worker (the worker closes checkouts).</summary>
    [Required]
    public string SecretKey { get; set; } = "";

    /// <summary>whsec_... of the webhook endpoint (or of `stripe listen` locally). API only.</summary>
    public string WebhookSecret { get; set; } = "";
}

/// <summary>Stripe Checkout: the user pays on Stripe's hosted page; card data never touches TicketFlow.</summary>
internal sealed class StripePaymentGateway(IStripeClient client) : IPaymentGateway
{
    internal const string ReservationIdKey = "reservation_id";

    public async Task<CheckoutSession> CreateCheckoutSessionAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        var metadata = new Dictionary<string, string> { [ReservationIdKey] = request.ReservationId.ToString() };
        var options = new SessionCreateOptions
        {
            Mode = "payment",
            ClientReferenceId = request.ReservationId.ToString(),
            CustomerEmail = request.CustomerEmail,
            ExpiresAt = request.ExpiresAt.UtcDateTime,
            SuccessUrl = request.SuccessUrl,
            CancelUrl = request.CancelUrl,
            Metadata = metadata,
            PaymentIntentData = new SessionPaymentIntentDataOptions { Metadata = metadata },
            LineItems = [.. request.Lines.Select(line => new SessionLineItemOptions
            {
                Quantity = 1,
                PriceData = new SessionLineItemPriceDataOptions
                {
                    Currency = request.Currency,
                    UnitAmount = (long)decimal.Round(line.Price * 100m, MidpointRounding.AwayFromZero),
                    ProductData = new SessionLineItemPriceDataProductDataOptions { Name = line.Name },
                },
            })],
        };

        // Same key for the same reservation: a double click or a retry gets the existing session back (Stripe keeps
        // idempotency keys for 24 h, far longer than a reservation stays payable).
        var session = await new SessionService(client).CreateAsync(
            options, new RequestOptions { IdempotencyKey = $"checkout-{request.ReservationId}" }, cancellationToken);
        return new CheckoutSession(session.Id, session.Url);
    }

    public async Task ExpireCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        var sessions = new SessionService(client);
        var session = await sessions.GetAsync(sessionId, cancellationToken: cancellationToken);
        if (session.Status != "open")
        {
            return; // already paid or expired - a payment that slipped through is refunded by the webhook handler
        }

        await sessions.ExpireAsync(sessionId, cancellationToken: cancellationToken);
    }

    public async Task RefundAsync(string paymentIntentId, string idempotencyKey, CancellationToken cancellationToken)
    {
        try
        {
            await new RefundService(client).CreateAsync(
                new RefundCreateOptions { PaymentIntent = paymentIntentId },
                new RequestOptions { IdempotencyKey = idempotencyKey },
                cancellationToken);
        }
        catch (StripeException ex) when (ex.StripeError?.Code == "charge_already_refunded")
        {
            // The money is already back - the goal of the call. Happens when a retry comes after Stripe forgot the
            // idempotency key (24 h), or when another path refunded the same payment.
        }
    }
}

/// <summary>
/// Checks the Stripe-Signature header (HMAC-SHA256 with the endpoint secret, 5 minute tolerance against replays)
/// and turns paid checkouts into <see cref="PaymentCompleted"/>.
/// </summary>
internal sealed class StripeWebhookParser(IOptions<StripeOptions> options) : IPaymentWebhookParser
{
    public bool TryRead(string payload, string? signatureHeader, out PaymentCompleted? completed)
    {
        completed = null;
        var secret = options.Value.WebhookSecret;
        if (string.IsNullOrEmpty(signatureHeader) || string.IsNullOrEmpty(secret))
        {
            return false;
        }

        Event stripeEvent;
        try
        {
            // The event's API version may differ from the library's; only the fields read below matter.
            stripeEvent = EventUtility.ConstructEvent(payload, signatureHeader, secret, throwOnApiVersionMismatch: false);
        }
        catch (StripeException)
        {
            return false;
        }

        // checkout.session.completed is "paid" right away for cards; delayed methods report the money later.
        if (stripeEvent.Type is not (EventTypes.CheckoutSessionCompleted or EventTypes.CheckoutSessionAsyncPaymentSucceeded)
            || stripeEvent.Data.Object is not Session { PaymentStatus: "paid" } session
            || session.Metadata is null
            || !session.Metadata.TryGetValue(StripePaymentGateway.ReservationIdKey, out var rawId)
            || !Guid.TryParse(rawId, out var reservationId))
        {
            return true; // genuine, but nothing for us (other event type, unpaid yet, not a TicketFlow checkout)
        }

        completed = new PaymentCompleted(
            reservationId,
            session.Id,
            session.PaymentIntentId,
            session.AmountTotal ?? 0,
            session.Currency,
            new DateTimeOffset(DateTime.SpecifyKind(stripeEvent.Created, DateTimeKind.Utc)));
        return true;
    }
}

/// <summary>Registered when Payments:Provider is Simulated: nothing may reach a payment provider.</summary>
internal sealed class DisabledPaymentGateway : IPaymentGateway
{
    public Task<CheckoutSession> CreateCheckoutSessionAsync(CheckoutRequest request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Payments:Provider is Simulated - there is no checkout.");

    public Task ExpireCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RefundAsync(string paymentIntentId, string idempotencyKey, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Payments:Provider is Simulated - there is nothing to refund.");
}

internal sealed class DisabledPaymentWebhookParser : IPaymentWebhookParser
{
    public bool TryRead(string payload, string? signatureHeader, out PaymentCompleted? completed)
    {
        completed = null;
        return false; // no provider configured: every webhook call is rejected
    }
}
