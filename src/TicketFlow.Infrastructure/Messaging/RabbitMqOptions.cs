namespace TicketFlow.Infrastructure.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
    public string ClientName { get; set; } = "ticketflow";

    /// <summary>Lets tests and local tooling run the API without a broker.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Delays of the delayed retries, one per retry. A message whose handler keeps failing is retried after
    /// each of them in turn and dead-lettered after the last. Unset = <see cref="DefaultRetryDelays"/>.
    /// An array (not a pre-filled list) on purpose: the configuration binder would append to a list's defaults.
    /// </summary>
    public TimeSpan[]? RetryDelays { get; set; }

    public static IReadOnlyList<TimeSpan> DefaultRetryDelays { get; } =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10)];

    public IReadOnlyList<TimeSpan> EffectiveRetryDelays => RetryDelays is { Length: > 0 } delays ? delays : DefaultRetryDelays;
}
