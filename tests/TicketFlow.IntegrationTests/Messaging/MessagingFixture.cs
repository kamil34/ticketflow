extern alias worker;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using TicketFlow.Application;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Users;
using TicketFlow.Infrastructure;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Outbox;
using TicketFlow.Infrastructure.Persistence;
using worker::TicketFlow.Worker.Consumers;

namespace TicketFlow.IntegrationTests.Messaging;

/// <summary>
/// Real RabbitMQ + its own PostgreSQL (Testcontainers), wired with the production Application/Infrastructure
/// registrations - the same composition the Worker uses, minus the hosted services, so each test decides
/// exactly when the outbox is relayed and when a consumer runs.
/// A separate database (not the ApiFactory one) keeps the outbox relay here from stealing rows that other
/// test classes running in parallel assert on.
/// </summary>
public sealed class MessagingFixture : IAsyncLifetime
{
    private const string BrokerUser = "ticketflow";
    private const string BrokerPassword = "ticketflow";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:4-management-alpine")
        .WithUsername(BrokerUser)
        .WithPassword(BrokerPassword)
        .Build();

    private ServiceProvider? _services;

    public IServiceProvider Services => _services ?? throw new InvalidOperationException("Fixture not initialized.");

    /// <summary>The delayed-retry tiers configured for these tests.</summary>
    public static IReadOnlyList<TimeSpan> RetryDelays { get; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _rabbit.StartAsync());

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = AppAccount.ConnectionString(_postgres.GetConnectionString()), // limited rights, as deployed
                ["RabbitMq:Enabled"] = "true",
                ["RabbitMq:HostName"] = _rabbit.Hostname,
                ["RabbitMq:Port"] = _rabbit.GetMappedPublicPort(5672).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RabbitMq:UserName"] = BrokerUser,
                ["RabbitMq:Password"] = BrokerPassword,
                ["RabbitMq:ClientName"] = "ticketflow-integration-tests",
                // Short delayed-retry tiers, so a test can watch a message go through all of them.
                ["RabbitMq:RetryDelays:0"] = "00:00:01",
                ["RabbitMq:RetryDelays:1"] = "00:00:02",
            })
            .Build();

        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddLogging()
            .AddApplication()
            .AddInfrastructure(configuration);

        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await AppAccount.MigrateAsync(_postgres.GetConnectionString(), seed: false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        await _rabbit.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    /// <summary>Runs the production outbox relay until no pending rows are left. Returns the number of published messages.</summary>
    public async Task<int> RelayOutboxAsync(IMessagePublisher? publisher = null)
    {
        var options = Services.GetRequiredService<IOptions<OutboxOptions>>().Value;
        var total = 0;
        while (true)
        {
            await using var scope = Services.CreateAsyncScope();
            var processor = publisher is null
                ? scope.ServiceProvider.GetRequiredService<OutboxProcessor>()
                : new OutboxProcessor(
                    scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>(), publisher, TimeProvider.System,
                    NullLogger<OutboxProcessor>.Instance);

            var published = await processor.ProcessBatchAsync(options, TestHelpers.Ct);
            total += published;
            if (published == 0)
            {
                return total;
            }
        }
    }

    /// <summary>A publisher with its own fresh channel - behaves like the first publish of a newly started process.</summary>
    internal RabbitMqPublisher CreateFreshPublisher() =>
        new RabbitMqPublisher(Services.GetRequiredService<RabbitMqConnection>(), TimeProvider.System);

    /// <summary>Starts the real Worker consumer (exactly as the generic host would) and stops it on dispose.</summary>
    internal async Task<RunningConsumer> StartTicketIssuanceConsumerAsync(CapturingLogger<TicketIssuanceConsumer> logger)
    {
        var consumer = ActivatorUtilities.CreateInstance<TicketIssuanceConsumer>(Services, (ILogger<TicketIssuanceConsumer>)logger);
        await consumer.StartAsync(TestHelpers.Ct);
        return new RunningConsumer(consumer);
    }

    public async Task<IChannel> OpenChannelAsync()
    {
        var connection = await Services.GetRequiredService<RabbitMqConnection>().GetAsync(TestHelpers.Ct);
        return await connection.CreateChannelAsync(cancellationToken: TestHelpers.Ct);
    }

    public async Task<T> WithDbAsync<T>(Func<TicketFlowDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>());
    }

    /// <summary>
    /// Creates a user, an event and a confirmed reservation through the domain model. Saving goes through the
    /// production interceptor, so the ReservationCreated/ReservationConfirmed outbox rows are written as in the API.
    /// </summary>
    public Task<Reservation> CreateConfirmedReservationAsync(int seats) => WithDbAsync(async db =>
    {
        var now = DateTimeOffset.UtcNow;
        var user = User.Create($"buyer-{Guid.NewGuid():N}@test.local", "Buyer", UserRole.Customer, now);
        var (@event, eventSeats) = Event.Create(
            $"Messaging test {Guid.NewGuid():N}", "Test venue", now.AddDays(7), [new SeatRowDefinition("A", seats, 50m)], now).Value;

        var reservation = Reservation.Create(user.Id, @event, [.. eventSeats], now, TimeSpan.FromMinutes(10)).Value;
        var confirmed = reservation.Confirm([.. eventSeats], now);
        Assert.True(confirmed.IsSuccess);

        db.Users.Add(user);
        db.Events.Add(@event);
        db.Seats.AddRange(eventSeats);
        db.Reservations.Add(reservation);
        await db.SaveChangesAsync(TestHelpers.Ct);
        return reservation;
    });

    internal sealed class RunningConsumer(TicketIssuanceConsumer consumer) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await consumer.StopAsync(CancellationToken.None);
            consumer.Dispose();
        }
    }
}
