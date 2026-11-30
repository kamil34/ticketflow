using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Application.Reservations;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Application.Payments;

public static class PaymentErrors
{
    public static readonly Error CheckoutDisabled = Error.Conflict(
        "Payment.CheckoutDisabled", "Online payments are not enabled - confirm the reservation directly.");
    public static readonly Error CheckoutRequired = Error.Conflict(
        "Payment.CheckoutRequired", "Reservations are paid through the checkout page.");
}

public sealed record CheckoutDto(string CheckoutUrl);

public enum PaymentOutcome
{
    Confirmed,

    /// <summary>The same payment was reported again (webhooks are delivered at least once).</summary>
    AlreadyConfirmed,

    /// <summary>The payment could not be accepted (hold over and seats released, wrong amount, ...) and was refunded.</summary>
    Refunded,

    /// <summary>Not a reservation of this installation - left alone.</summary>
    Ignored,
}

/// <summary>Starts (or resumes) the provider's hosted checkout for a pending reservation of the current user.</summary>
public sealed record StartCheckoutCommand(Guid ReservationId)
{
    /// <summary>Stripe wants a checkout to stay open for at least 30 minutes, longer than a seat hold.</summary>
    public static readonly TimeSpan CheckoutOpenAfterHold = TimeSpan.FromMinutes(35);
}

/// <summary>Webhook: the provider reports a paid checkout. Confirms the reservation or refunds the payment.</summary>
public sealed record CompletePaymentCommand(PaymentCompleted Payment);

/// <summary>The reservation expired or was cancelled: close its checkout so nobody pays for released seats.</summary>
public sealed record CloseCheckoutCommand(Guid ReservationId);

internal sealed class StartCheckoutCommandHandler(
    IAppDbContext db,
    ICurrentUser currentUser,
    IPaymentGateway gateway,
    IOptions<PaymentOptions> options,
    TimeProvider clock) : ICommandHandler<StartCheckoutCommand, CheckoutDto>
{
    public async Task<Result<CheckoutDto>> Handle(StartCheckoutCommand command, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (settings.Provider != PaymentProvider.Stripe)
        {
            return PaymentErrors.CheckoutDisabled;
        }

        var loaded = await ReservationLoader.LoadOwnedAsync(db, currentUser, command.ReservationId, cancellationToken);
        if (loaded is null)
        {
            return ReservationErrors.NotFound;
        }

        var (reservation, _, @event, _) = loaded.Value;
        var now = clock.GetUtcNow();
        if (@event.IsCancelled)
        {
            return EventErrors.Cancelled;
        }

        if (reservation.Status != ReservationStatus.Pending)
        {
            return ReservationErrors.NotPending;
        }

        if (reservation.IsHoldExpired(now))
        {
            return ReservationErrors.Expired;
        }

        var email = await db.Users.Where(u => u.Id == reservation.UserId).Select(u => u.Email).SingleAsync(cancellationToken);
        var webUrl = settings.PublicWebUrl.TrimEnd('/');

        // Every value is derived from the reservation (not from "now"), so asking again sends identical parameters
        // and the provider's idempotency returns the same checkout instead of opening a second one.
        // When the hold runs out first, the worker closes the checkout (CloseCheckoutCommand).
        var session = await gateway.CreateCheckoutSessionAsync(
            new CheckoutRequest(
                reservation.Id,
                email,
                [.. reservation.Items.Select(i => new CheckoutLine($"{@event.Title} - {i.SeatLabel}", i.Price))],
                settings.Currency,
                reservation.ExpiresAt + StartCheckoutCommand.CheckoutOpenAfterHold,
                $"{webUrl}/reservations?paid={reservation.Id}",
                $"{webUrl}/reservations"),
            cancellationToken);

        var attached = reservation.AttachCheckoutSession(session.Id, now);
        if (attached.IsFailure)
        {
            return attached.Error!;
        }

        var saved = await ReservationLoader.TrySaveAsync(db, cancellationToken);
        return saved.IsSuccess ? new CheckoutDto(session.Url) : saved.Error!;
    }
}

internal sealed class CompletePaymentCommandHandler(
    IAppDbContext db,
    IPaymentGateway gateway,
    IOptions<PaymentOptions> options,
    ILogger<CompletePaymentCommandHandler> logger) : ICommandHandler<CompletePaymentCommand, PaymentOutcome>
{
    public async Task<Result<PaymentOutcome>> Handle(CompletePaymentCommand command, CancellationToken cancellationToken)
    {
        var payment = command.Payment;
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.Id == payment.ReservationId, cancellationToken);
        if (reservation is null)
        {
            // Stripe sends every event of the account to every endpoint: a local `stripe listen` and a deployed demo on
            // the same test account each see the other's payments. Refunding here would undo someone else's sale.
            logger.LogWarning("Payment {SessionId} is for reservation {ReservationId}, which this installation doesn't know - ignored",
                payment.SessionId, payment.ReservationId);
            return PaymentOutcome.Ignored;
        }

        // The same checkout reported again. A paid checkout for an already confirmed reservation that is NOT the
        // linked one would be a second payment - that one falls through to Confirm (fails) and is refunded.
        if (reservation.Status == ReservationStatus.Confirmed && (reservation.CheckoutSessionId ?? payment.SessionId) == payment.SessionId)
        {
            return PaymentOutcome.AlreadyConfirmed;
        }

        var expected = ToMinorUnits(reservation.TotalPrice);
        if (payment.AmountMinor != expected || !string.Equals(payment.Currency, options.Value.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return await RefundAsync(
                payment, $"paid {payment.AmountMinor} {payment.Currency}, expected {expected} {options.Value.Currency}", LogLevel.Error, cancellationToken);
        }

        var eventStatus = await db.Events.Where(e => e.Id == reservation.EventId).Select(e => e.Status).SingleAsync(cancellationToken);
        if (eventStatus == EventStatus.Cancelled)
        {
            return await RefundAsync(payment, "event cancelled", LogLevel.Warning, cancellationToken);
        }

        var seatIds = reservation.SeatIds;
        var seats = await db.Seats.Where(s => seatIds.Contains(s.Id)).ToListAsync(cancellationToken);

        // Checked against the payment time: paid within the hold counts, even if the webhook comes a bit later.
        var confirmed = reservation.Confirm(seats, payment.PaidAt, new ProviderPayment(payment.SessionId, payment.PaymentIntentId));
        if (confirmed.IsFailure)
        {
            // Typically: paid after the hold ended and the seats were released (maybe sold to someone else),
            // or a second payment for an already confirmed reservation.
            return await RefundAsync(payment, confirmed.Error!.Code, LogLevel.Warning, cancellationToken);
        }

        // A conflict (expiry job, cancel) fails the webhook call; the provider retries and we decide again on fresh data.
        var saved = await ReservationLoader.TrySaveAsync(db, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        logger.LogInformation("Reservation {ReservationId} paid ({SessionId})", reservation.Id, payment.SessionId);
        return PaymentOutcome.Confirmed;
    }

    internal static long ToMinorUnits(decimal amount) => (long)decimal.Round(amount * 100m, MidpointRounding.AwayFromZero);

    private async Task<Result<PaymentOutcome>> RefundAsync(PaymentCompleted payment, string reason, LogLevel level, CancellationToken cancellationToken)
    {
        // One key per checkout: a redelivered webhook can't refund twice.
        await gateway.RefundAsync(payment.PaymentIntentId, $"refund-{payment.SessionId}", cancellationToken);
        logger.Log(level, "Payment {SessionId} for reservation {ReservationId} refunded: {Reason}", payment.SessionId, payment.ReservationId, reason);
        return PaymentOutcome.Refunded;
    }
}

internal sealed class CloseCheckoutCommandHandler(IAppDbContext db, IPaymentGateway gateway) : ICommandHandler<CloseCheckoutCommand, bool>
{
    public async Task<Result<bool>> Handle(CloseCheckoutCommand command, CancellationToken cancellationToken)
    {
        var reservation = await db.Reservations.AsNoTracking()
            .Where(r => r.Id == command.ReservationId)
            .Select(r => new { r.Status, r.CheckoutSessionId })
            .SingleOrDefaultAsync(cancellationToken);

        if (reservation?.CheckoutSessionId is null || reservation.Status is ReservationStatus.Pending or ReservationStatus.Confirmed)
        {
            return false; // no checkout, or nothing to close (still payable / already paid)
        }

        await gateway.ExpireCheckoutSessionAsync(reservation.CheckoutSessionId, cancellationToken);
        return true;
    }
}
