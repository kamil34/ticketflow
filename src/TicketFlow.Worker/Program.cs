using Serilog;
using TicketFlow.Application;
using TicketFlow.Infrastructure;
using TicketFlow.Infrastructure.Outbox;
using TicketFlow.Infrastructure.Telemetry;
using TicketFlow.Worker.Consumers;
using TicketFlow.Worker.Jobs;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());

builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration)
    .AddTicketFlowTelemetry(builder.Configuration, "ticketflow-worker");

builder.Services.AddHostedService<OutboxNotificationListener>();
builder.Services.AddHostedService<OutboxRelayService>();
builder.Services.AddHostedService<MessageRetentionService>();
builder.Services.AddHostedService<ReservationExpiryService>();
builder.Services.AddHostedService<TicketIssuanceConsumer>();
builder.Services.AddHostedService<TicketEmailConsumer>();
builder.Services.AddHostedService<WaitlistOfferConsumer>();
builder.Services.AddHostedService<WaitlistOfferEmailConsumer>();
builder.Services.AddHostedService<CheckoutCleanupConsumer>();
builder.Services.AddHostedService<EventCancellationConsumer>();
builder.Services.AddHostedService<RefundPaymentConsumer>();
builder.Services.AddHostedService<RefundEmailConsumer>();

var host = builder.Build();
await host.RunAsync();
