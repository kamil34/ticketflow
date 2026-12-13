using TicketFlow.Api.Auth;
using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Admin;
using TicketFlow.Application.Audit;
using TicketFlow.Application.Common;

namespace TicketFlow.Api.Endpoints;

internal static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin").WithTags("Admin").RequireAuthorization(AuthConstants.AdminPolicy);

        group.MapGet("/sales", async (
                IQueryHandler<GetSalesOverviewQuery, IReadOnlyList<SalesOverviewItemDto>> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetSalesOverviewQuery(), ct)).Match(list => TypedResults.Ok(list)))
            .Produces<IReadOnlyList<SalesOverviewItemDto>>()
            .WithSummary("Sales per event: upcoming events, then the last 30 days (admin only)");

        group.MapGet("/events/{eventId:guid}/sales", async (
                Guid eventId,
                IQueryHandler<GetEventSalesQuery, EventSalesDto> handler,
                CancellationToken ct) =>
            (await handler.Handle(new GetEventSalesQuery(eventId), ct)).Match(sales => TypedResults.Ok(sales)))
            .Produces<EventSalesDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Sales of one event: seats, money, reservation statuses, check-ins, sales per day (admin only)");

        group.MapGet("/audit", async (
                [AsParameters] GetAuditLogQuery query,
                IQueryHandler<GetAuditLogQuery, PagedResult<AuditEntryDto>> handler,
                CancellationToken ct) =>
            (await handler.Handle(query, ct)).Match(page => TypedResults.Ok(page)))
            .Validate<GetAuditLogQuery>()
            .Produces<PagedResult<AuditEntryDto>>()
            .WithSummary("Audit log, newest first: event changes and staff sign-ins (admin only)");

        return app;
    }
}
