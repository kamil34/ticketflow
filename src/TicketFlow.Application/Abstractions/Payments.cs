namespace TicketFlow.Application.Abstractions;

/// <summary>Hosted checkout of an external payment provider (Stripe Checkout).</summary>
public interface IPaymentGateway
{
    /// <summary>Idempotent per reservation: asking again for the same reservation returns the same checkout.</summary>
    Task<CheckoutSession> CreateCheckoutSessionAsync(CheckoutRequest request, CancellationToken cancellationToken);

    /// <summary>Closes an open checkout so it can't be paid any more. No-op when it is already closed.</summary>
    Task ExpireCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Full refund of a payment. The idempotency key makes a retried refund safe.</summary>
    Task RefundAsync(string paymentIntentId, string idempotencyKey, CancellationToken cancellationToken);
}

public sealed record CheckoutRequest(
    Guid ReservationId,
    string CustomerEmail,
    IReadOnlyList<CheckoutLine> Lines,
    string Currency,
    DateTimeOffset ExpiresAt,
    string SuccessUrl,
    string CancelUrl);

/// <summary>One line of a checkout session: a seat with its name and price.</summary>
/// <param name="Price">Gross price in the main currency unit (e.g. 120.50 PLN).</param>
public sealed record CheckoutLine(string Name, decimal Price);

public sealed record CheckoutSession(string Id, string Url);

/// <summary>Verifies and reads the provider's webhook calls.</summary>
public interface IPaymentWebhookParser
{
    /// <summary>Checks the webhook signature over the raw payload and reads the event.</summary>
    /// <returns>
    /// false when the signature is missing or wrong (the request is not from the provider). true otherwise, with
    /// <paramref name="completed"/> set for a paid checkout of a reservation and null for events we don't act on.
    /// </returns>
    bool TryRead(string payload, string? signatureHeader, out PaymentCompleted? completed);
}

/// <summary>A verified "checkout paid" notification from the provider's webhook.</summary>
/// <param name="AmountMinor">Amount actually paid in minor units (grosze / cents).</param>
public sealed record PaymentCompleted(
    Guid ReservationId,
    string SessionId,
    string PaymentIntentId,
    long AmountMinor,
    string Currency,
    DateTimeOffset PaidAt);
