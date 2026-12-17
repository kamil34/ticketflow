extern alias worker;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Application.Payments;
using TicketFlow.Application.Reservations;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Infrastructure.Persistence;
using worker::TicketFlow.Worker.Jobs;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>
/// Stripe Checkout flow against a second API host configured with Payments:Provider = Stripe. Same database and
/// JWT key as the default (simulated) host. Stripe itself is replaced by <see cref="FakePaymentGateway"/>, but webhook
/// signatures are verified for real by Stripe.net with a test endpoint secret.
/// </summary>
[Collection(ReconciliationCollection.Name)]
public sealed class PaymentTests(ApiFactory factory) : IAsyncDisposable
{
    private const string WebhookSecret = "whsec_integration_tests_0123456789";
    private const string WebhookUrl = "/api/payments/stripe/webhook";

    private readonly FakePaymentGateway _gateway = new();
    private WebApplicationFactory<Program>? _stripeHost;

    private WebApplicationFactory<Program> StripeHost => _stripeHost ??= factory.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("Payments:Provider", "Stripe");
        builder.UseSetting("Payments:Stripe:SecretKey", "sk_test_not_used_by_the_fake");
        builder.UseSetting("Payments:Stripe:WebhookSecret", WebhookSecret);
        builder.UseSetting("Payments:PublicWebUrl", "https://tickets.test/");
        builder.ConfigureTestServices(services => services.AddSingleton<IPaymentGateway>(_gateway));
    });

    public async ValueTask DisposeAsync()
    {
        if (_stripeHost is not null)
        {
            await _stripeHost.DisposeAsync();
        }
    }

    // ---------- simulated provider (default host) ----------

    [Fact]
    public async Task SimulatedProvider_ReportsItself_AndRefusesCheckoutAndWebhooks()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        var reservation = await ReserveAsync(client, seats: 1);

        var config = await client.GetFromJsonAsync<JsonElement>("/api/payments/config", Ct);
        var checkout = await client.PostAsync($"/api/reservations/{reservation.Id}/checkout", null, Ct);
        var webhook = await PostWebhookAsync(factory.CreateClient(), PaidEvent(reservation.Id, "cs_x", 5000));

        Assert.Equal("Simulated", config.GetProperty("provider").GetString());
        Assert.Equal(HttpStatusCode.Conflict, checkout.StatusCode);
        Assert.Contains("Payment.CheckoutDisabled", await checkout.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, webhook.StatusCode);
    }

    // ---------- Stripe provider ----------

    [Fact]
    public async Task Stripe_DirectConfirm_IsRefused()
    {
        var (client, reservation) = await StripeReservationAsync();

        var response = await client.PostAsync($"/api/reservations/{reservation.Id}/confirm", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Payment.CheckoutRequired", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Stripe_Checkout_SendsTheReservationToStripe_AndLinksTheSession()
    {
        var (client, reservation) = await StripeReservationAsync(seats: 2);

        var first = await (await client.PostAsync($"/api/reservations/{reservation.Id}/checkout", null, Ct)).ReadAsync<CheckoutDto>();
        var second = await (await client.PostAsync($"/api/reservations/{reservation.Id}/checkout", null, Ct)).ReadAsync<CheckoutDto>();

        Assert.Equal(first.CheckoutUrl, second.CheckoutUrl); // same session, no second payment possible
        var request = _gateway.Checkouts.First(c => c.ReservationId == reservation.Id);
        Assert.Equal(2, request.Lines.Count);
        Assert.Equal(reservation.TotalPrice, request.Lines.Sum(l => l.Price));
        Assert.Equal("pln", request.Currency);
        // PostgreSQL keeps microseconds, the clock on Linux has 100 ns ticks.
        Assert.Equal(reservation.ExpiresAt + StartCheckoutCommand.CheckoutOpenAfterHold, request.ExpiresAt, TimeSpan.FromMilliseconds(1));
        Assert.Equal($"https://tickets.test/reservations?paid={reservation.Id}", request.SuccessUrl);
        Assert.Equal(FakePaymentGateway.SessionIdFor(reservation.Id), await SessionIdAsync(reservation.Id));
    }

    [Fact]
    public async Task Stripe_PaidWebhook_ConfirmsOnce_EvenWhenDeliveredTwice()
    {
        var (_, reservation) = await StripeReservationAsync(seats: 2);
        var sessionId = FakePaymentGateway.SessionIdFor(reservation.Id);
        var payload = PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice));
        var stripe = StripeHost.CreateClient();

        var first = await PostWebhookAsync(stripe, payload);
        var redelivered = await PostWebhookAsync(stripe, payload);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, redelivered.StatusCode);
        Assert.Equal(ReservationStatus.Confirmed, await StatusAsync(reservation.Id));
        Assert.Equal(1, await ConfirmedEventsAsync(reservation.Id)); // tickets are issued once
        Assert.DoesNotContain(_gateway.Refunds, r => r.IdempotencyKey == $"refund-{sessionId}");
    }

    [Fact]
    public async Task Stripe_WebhookWithWrongSignature_IsRejected()
    {
        var (_, reservation) = await StripeReservationAsync();
        var payload = PaidEvent(reservation.Id, FakePaymentGateway.SessionIdFor(reservation.Id), ToMinor(reservation.TotalPrice));

        var forged = await PostWebhookAsync(StripeHost.CreateClient(), payload, secret: "whsec_attacker");
        using var unsignedBody = new StringContent(payload, Encoding.UTF8, "application/json");
        var unsigned = await StripeHost.CreateClient().PostAsync(WebhookUrl, unsignedBody, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unsigned.StatusCode);
        Assert.Equal(ReservationStatus.Pending, await StatusAsync(reservation.Id));
    }

    [Fact]
    public async Task Stripe_PaymentForCancelledReservation_IsRefunded()
    {
        var (client, reservation) = await StripeReservationAsync();
        (await client.PostAsync($"/api/reservations/{reservation.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();
        var sessionId = FakePaymentGateway.SessionIdFor(reservation.Id);

        var response = await PostWebhookAsync(StripeHost.CreateClient(), PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ReservationStatus.Cancelled, await StatusAsync(reservation.Id));
        Assert.Contains(_gateway.Refunds, r => r == ($"pi_{sessionId}", $"refund-{sessionId}"));
    }

    [Fact]
    public async Task Stripe_WrongAmount_IsRefunded_AndTheReservationStaysPending()
    {
        var (_, reservation) = await StripeReservationAsync();
        var sessionId = FakePaymentGateway.SessionIdFor(reservation.Id);

        var response = await PostWebhookAsync(StripeHost.CreateClient(), PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice) - 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ReservationStatus.Pending, await StatusAsync(reservation.Id));
        Assert.Contains(_gateway.Refunds, r => r.IdempotencyKey == $"refund-{sessionId}");
    }

    [Fact]
    public async Task Stripe_PaidWithinTheHold_WebhookAfterTheHold_StillConfirms()
    {
        var (_, reservation) = await StripeReservationAsync();
        var paidAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        // The hold ended a minute ago, the payment happened a minute before that; the expiry job hasn't run yet.
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE reservations SET "ExpiresAt" = {paidAt.AddMinutes(1)} WHERE "Id" = {reservation.Id}""", Ct));

        var response = await PostWebhookAsync(StripeHost.CreateClient(),
            PaidEvent(reservation.Id, FakePaymentGateway.SessionIdFor(reservation.Id), ToMinor(reservation.TotalPrice), created: paidAt));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ReservationStatus.Confirmed, await StatusAsync(reservation.Id));
    }

    [Fact]
    public async Task Stripe_OversizedWebhook_IsRejected_EvenWithoutContentLength()
    {
        var huge = new string('x', 300 * 1024);
        var stripe = StripeHost.CreateClient();

        using var sized = new StringContent(huge, Encoding.UTF8, "application/json");
        var withLength = await stripe.PostAsync(WebhookUrl, sized, Ct);
        using var chunked = new StreamContent(new UnknownLengthStream(Encoding.UTF8.GetBytes(huge))); // no Content-Length
        var withoutLength = await stripe.PostAsync(WebhookUrl, chunked, Ct);

        Assert.Null(chunked.Headers.ContentLength);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, withLength.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, withoutLength.StatusCode);
    }

    [Fact]
    public async Task Stripe_UnpaidOrForeignCheckout_IsAcknowledgedAndIgnored()
    {
        var (_, reservation) = await StripeReservationAsync();
        var stripe = StripeHost.CreateClient();
        var sessionId = FakePaymentGateway.SessionIdFor(reservation.Id);

        var unpaid = await PostWebhookAsync(stripe, PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice), paymentStatus: "unpaid"));
        var otherType = await PostWebhookAsync(stripe, PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice), type: "checkout.session.expired"));

        Assert.Equal(HttpStatusCode.OK, unpaid.StatusCode);
        Assert.Equal(HttpStatusCode.OK, otherType.StatusCode);
        Assert.Equal(ReservationStatus.Pending, await StatusAsync(reservation.Id));
    }

    [Fact]
    public async Task Stripe_CloseCheckout_ExpiresTheSessionOfAReleasedReservation_Only()
    {
        var (client, pending) = await StripeReservationAsync();
        var (otherClient, cancelled) = await StripeReservationAsync();
        (await otherClient.PostAsync($"/api/reservations/{cancelled.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();
        GC.KeepAlive(client);

        await using var scope = StripeHost.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<CloseCheckoutCommand, bool>>();
        var closedCancelled = await handler.Handle(new CloseCheckoutCommand(cancelled.Id), Ct);
        var closedPending = await handler.Handle(new CloseCheckoutCommand(pending.Id), Ct);

        Assert.True(closedCancelled.Value);
        Assert.False(closedPending.Value); // still payable - must stay open
        Assert.Contains(FakePaymentGateway.SessionIdFor(cancelled.Id), _gateway.Expired);
        Assert.DoesNotContain(FakePaymentGateway.SessionIdFor(pending.Id), _gateway.Expired);
    }

    [Fact]
    public async Task Stripe_EventCancelledAfterPayment_RefundsThroughStripe_OnceForTheCheckout()
    {
        var (_, reservation) = await StripeReservationAsync();
        var sessionId = FakePaymentGateway.SessionIdFor(reservation.Id);
        (await PostWebhookAsync(StripeHost.CreateClient(), PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice))))
            .EnsureSuccessStatusCode();
        await CancelEventAsync(reservation.EventId);

        await using var scope = StripeHost.Services.CreateAsyncScope();
        var release = await scope.ServiceProvider.GetRequiredService<ICommandHandler<ReleaseReservationOfCancelledEventCommand, bool>>()
            .Handle(new ReleaseReservationOfCancelledEventCommand(reservation.Id), Ct);
        var refund = await scope.ServiceProvider.GetRequiredService<ICommandHandler<RefundPaymentCommand, bool>>()
            .Handle(new RefundPaymentCommand(reservation.Id), Ct);

        Assert.True(release.Value);
        Assert.True(refund.Value);
        Assert.Equal(ReservationStatus.Refunded, await StatusAsync(reservation.Id));
        // Same idempotency key as a webhook-path refund: Stripe never refunds this checkout twice.
        Assert.Contains(_gateway.Refunds, r => r == ($"pi_{sessionId}", $"refund-{sessionId}"));
    }

    [Fact]
    public async Task Stripe_PaymentAfterTheEventWasCancelled_IsRefunded()
    {
        var (_, reservation) = await StripeReservationAsync();
        var sessionId = FakePaymentGateway.SessionIdFor(reservation.Id);
        await CancelEventAsync(reservation.EventId);

        var response = await PostWebhookAsync(StripeHost.CreateClient(), PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ReservationStatus.Pending, await StatusAsync(reservation.Id)); // the worker cancels it
        Assert.Contains(_gateway.Refunds, r => r.IdempotencyKey == $"refund-{sessionId}");
    }

    [Fact]
    public async Task Stripe_PaymentForAReservationThisInstallationDoesNotKnow_IsIgnored_NotRefunded()
    {
        // Another installation on the same Stripe account (e.g. a local `stripe listen` next to the demo).
        var foreign = Guid.NewGuid();

        var response = await PostWebhookAsync(StripeHost.CreateClient(), PaidEvent(foreign, "cs_foreign_1", 5000));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(_gateway.Refunds, r => r.IdempotencyKey == "refund-cs_foreign_1");
    }

    [Fact]
    public async Task Stripe_LostRefundMessage_IsSentByReconciliation_ExactlyOnce()
    {
        var (_, reservation) = await StripeReservationAsync();
        var sessionId = FakePaymentGateway.SessionIdFor(reservation.Id);
        (await PostWebhookAsync(StripeHost.CreateClient(), PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice))))
            .EnsureSuccessStatusCode();
        await CancelEventAsync(reservation.EventId);
        await using (var scope = StripeHost.Services.CreateAsyncScope())
        {
            var released = await scope.ServiceProvider.GetRequiredService<ICommandHandler<ReleaseReservationOfCancelledEventCommand, bool>>()
                .Handle(new ReleaseReservationOfCancelledEventCommand(reservation.Id), Ct);
            Assert.True(released.Value);
        }

        // ReservationRefunded was dead-lettered (say Stripe was down): the refund never went out.
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE reservations SET "RefundedAt" = now() - interval '10 minutes' WHERE "Id" = {reservation.Id}""", Ct));
        var reconciliation = CreateReconciliation(StripeHost.Services);

        await reconciliation.RunOnceAsync(Ct);
        await reconciliation.RunOnceAsync(Ct); // the next tick finds nothing left

        Assert.Single(_gateway.Refunds, r => r.IdempotencyKey == $"refund-{sessionId}");
        Assert.NotNull(await factory.WithDbAsync(db =>
            db.Reservations.Where(r => r.Id == reservation.Id).Select(r => r.RefundIssuedAt).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Stripe_RefundThatKeepsFailing_BacksOff_AndGoesThroughOnceStripeIsBack()
    {
        var (_, reservation) = await StripeReservationAsync();
        var sessionId = FakePaymentGateway.SessionIdFor(reservation.Id);
        (await PostWebhookAsync(StripeHost.CreateClient(), PaidEvent(reservation.Id, sessionId, ToMinor(reservation.TotalPrice))))
            .EnsureSuccessStatusCode();
        await CancelEventAsync(reservation.EventId);
        await using (var scope = StripeHost.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandHandler<ReleaseReservationOfCancelledEventCommand, bool>>()
                .Handle(new ReleaseReservationOfCancelledEventCommand(reservation.Id), Ct);
        }

        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE reservations SET "RefundedAt" = now() - interval '10 minutes' WHERE "Id" = {reservation.Id}""", Ct));
        var reconciliation = CreateReconciliation(StripeHost.Services);
        _gateway.FailRefunds = true;

        await reconciliation.RunOnceAsync(Ct);
        var callsAfterFailure = _gateway.RefundCalls;
        await reconciliation.RunOnceAsync(Ct); // still backing off - Stripe isn't called again

        var (attempts, nextAttempt) = await factory.WithDbAsync(async db =>
        {
            var r = await db.Reservations.AsNoTracking().SingleAsync(x => x.Id == reservation.Id, Ct);
            return (r.RefundAttempts, r.NextRefundAttemptAt);
        });
        Assert.Equal(1, attempts);
        Assert.True(nextAttempt > DateTimeOffset.UtcNow);
        Assert.Equal(callsAfterFailure, _gateway.RefundCalls);

        // Stripe is back and the backoff has passed.
        _gateway.FailRefunds = false;
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE reservations SET "NextRefundAttemptAt" = now() - interval '1 second' WHERE "Id" = {reservation.Id}""", Ct));
        await reconciliation.RunOnceAsync(Ct);

        Assert.Single(_gateway.Refunds, r => r.IdempotencyKey == $"refund-{sessionId}");
        Assert.NotNull(await factory.WithDbAsync(db =>
            db.Reservations.Where(r => r.Id == reservation.Id).Select(r => r.RefundIssuedAt).SingleAsync(Ct)));
    }

    // ---------- helpers ----------

    /// <summary>A pending reservation of a fresh user, with the checkout already started on the Stripe host.</summary>
    private async Task<(HttpClient Client, ReservationDto Reservation)> StripeReservationAsync(int seats = 1)
    {
        using var simulated = await factory.CreateAuthenticatedClientAsync();
        var reservation = await ReserveAsync(simulated, seats);

        var client = StripeHost.CreateClient();
        client.DefaultRequestHeaders.Authorization = simulated.DefaultRequestHeaders.Authorization; // same JWT key
        (await client.PostAsync($"/api/reservations/{reservation.Id}/checkout", null, Ct)).EnsureSuccessStatusCode();
        return (client, reservation);
    }

    private async Task<ReservationDto> ReserveAsync(HttpClient client, int seats)
    {
        var map = await CreateEventAsync(factory);
        var seatIds = map.Seats.Where(s => s.Status == SeatStatus.Available).Take(seats).Select(s => s.Id).ToList();
        return await (await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, seatIds), Ct)).ReadAsync<ReservationDto>();
    }

    internal static CancellationReconciliationService CreateReconciliation(IServiceProvider services)
    {
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        return new CancellationReconciliationService(
            scopes,
            new EventCancellationProcessor(scopes, NullLogger<EventCancellationProcessor>.Instance),
            services.GetRequiredService<PostgresAdvisoryLock>(),
            Options.Create(new ReconciliationOptions()),
            TimeProvider.System,
            NullLogger<CancellationReconciliationService>.Instance);
    }

    private async Task CancelEventAsync(Guid eventId)
    {
        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/events/{eventId}/cancel", new CancelEventRequest("Cancelled in a test"), Ct)).EnsureSuccessStatusCode();
    }

    private Task<ReservationStatus> StatusAsync(Guid reservationId) =>
        factory.WithDbAsync(db => db.Reservations.Where(r => r.Id == reservationId).Select(r => r.Status).SingleAsync(Ct));

    private Task<string?> SessionIdAsync(Guid reservationId) =>
        factory.WithDbAsync(db => db.Reservations.Where(r => r.Id == reservationId).Select(r => r.CheckoutSessionId).SingleAsync(Ct));

    private async Task<int> ConfirmedEventsAsync(Guid reservationId) =>
        (await factory.WithDbAsync(db => db.OutboxMessages.Where(m => m.RoutingKey == "reservation.confirmed.v1").Select(m => m.Payload).ToListAsync(Ct)))
        .Count(p => p.Contains(reservationId.ToString(), StringComparison.Ordinal));

    private static long ToMinor(decimal amount) => (long)(amount * 100m);

    private static string PaidEvent(
        Guid reservationId, string sessionId, long amount, DateTimeOffset? created = null,
        string type = "checkout.session.completed", string paymentStatus = "paid") =>
        JsonSerializer.Serialize(new
        {
            id = $"evt_{Guid.NewGuid():N}",
            @object = "event",
            type,
            api_version = "2025-01-01",
            created = (created ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds(),
            livemode = false,
            data = new
            {
                @object = new
                {
                    id = sessionId,
                    @object = "checkout.session",
                    status = "complete",
                    payment_status = paymentStatus,
                    amount_total = amount,
                    currency = "pln",
                    payment_intent = $"pi_{sessionId}",
                    metadata = new Dictionary<string, string> { ["reservation_id"] = reservationId.ToString() },
                },
            },
        });

    private static async Task<HttpResponseMessage> PostWebhookAsync(HttpClient client, string payload, string secret = WebhookSecret)
    {
        // Stripe's scheme: HMAC-SHA256 over "<unix time>.<raw body>" with the endpoint secret.
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{payload}")));
        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Stripe-Signature", $"t={timestamp},v1={signature}");
        return await client.SendAsync(request, Ct);
    }
}

internal sealed class FakePaymentGateway : IPaymentGateway
{
    public ConcurrentBag<CheckoutRequest> Checkouts { get; } = [];
    public ConcurrentBag<string> Expired { get; } = [];
    public ConcurrentBag<(string PaymentIntentId, string IdempotencyKey)> Refunds { get; } = [];

    /// <summary>Simulates Stripe being down for refunds.</summary>
    public bool FailRefunds { get; set; }

    private int _refundCalls;

    public int RefundCalls => _refundCalls;

    public static string SessionIdFor(Guid reservationId) => $"cs_test_{reservationId:N}";

    public Task<CheckoutSession> CreateCheckoutSessionAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        Checkouts.Add(request);
        var id = SessionIdFor(request.ReservationId); // idempotent per reservation, like the real call
        return Task.FromResult(new CheckoutSession(id, $"https://checkout.stripe.test/{id}"));
    }

    public Task ExpireCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        Expired.Add(sessionId);
        return Task.CompletedTask;
    }

    public Task RefundAsync(string paymentIntentId, string idempotencyKey, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _refundCalls);
        if (FailRefunds)
        {
            throw new HttpRequestException("Stripe is not reachable");
        }

        Refunds.Add((paymentIntentId, idempotencyKey));
        return Task.CompletedTask;
    }
}

/// <summary>A stream that can't report its length, so HttpClient sends the body without Content-Length.</summary>
internal sealed class UnknownLengthStream(byte[] data) : MemoryStream(data)
{
    public override bool CanSeek => false;
}
