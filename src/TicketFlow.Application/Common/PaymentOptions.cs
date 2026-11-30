namespace TicketFlow.Application.Common;

public enum PaymentProvider
{
    /// <summary>No real payment: "Pay" confirms the reservation directly. Default, so the demo runs without any keys.</summary>
    Simulated = 0,

    /// <summary>Stripe Checkout (test mode keys are enough); the reservation is confirmed by the webhook.</summary>
    Stripe = 1,
}

public sealed class PaymentOptions
{
    public const string SectionName = "Payments";

    public PaymentProvider Provider { get; set; } = PaymentProvider.Simulated;

    /// <summary>Lower-case ISO currency code sent to the provider; seat prices are in this currency.</summary>
    public string Currency { get; set; } = "pln";

    /// <summary>Public URL of the web app - the provider sends the user back to it after the checkout.</summary>
    public string PublicWebUrl { get; set; } = "http://localhost:8080";
}
