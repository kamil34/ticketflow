using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Audit;

namespace TicketFlow.Application.Audit;

/// <summary>Adds entries to the current unit of work: the handler's SaveChanges stores the change and its entry, or neither.</summary>
internal sealed class AuditTrail(IAppDbContext db, ICurrentUser currentUser, IClientContext client, TimeProvider clock)
{
    public void Record(string action, Guid subjectId, string details) => Record(currentUser.UserId, action, subjectId, details);

    /// <summary>For requests that aren't authenticated yet (signing in).</summary>
    public void Record(Guid actorId, string action, Guid? subjectId, string details) =>
        db.AuditEntries.Add(AuditEntry.Record(actorId, action, subjectId, details, client.IpAddress, clock.GetUtcNow()));
}

/// <summary>One audit log entry as shown to the admin.</summary>
/// <param name="ActorEmail">Null when the account no longer exists.</param>
public sealed record AuditEntryDto(
    Guid Id, DateTimeOffset OccurredAt, string Action, Guid ActorId, string? ActorName, string? ActorEmail,
    Guid? SubjectId, string Details, string? IpAddress);

/// <summary>The audit log, newest first (admin only).</summary>
public sealed record GetAuditLogQuery(string? Action, int Page = 1, int PageSize = 50)
{
    public const int MaxPage = 1000;
}

public sealed class GetAuditLogQueryValidator : AbstractValidator<GetAuditLogQuery>
{
    public GetAuditLogQueryValidator()
    {
        RuleFor(x => x.Page).InclusiveBetween(1, GetAuditLogQuery.MaxPage);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Action).MaximumLength(AuditEntry.ActionMaxLength);
    }
}

internal sealed class GetAuditLogQueryHandler(IAppDbContext db) : IQueryHandler<GetAuditLogQuery, PagedResult<AuditEntryDto>>
{
    public async Task<Result<PagedResult<AuditEntryDto>>> Handle(GetAuditLogQuery query, CancellationToken cancellationToken)
    {
        var entries = db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            entries = entries.Where(e => e.Action == query.Action);
        }

        var total = await entries.CountAsync(cancellationToken);
        var page = entries
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize);

        var items = await page
            .GroupJoin(db.Users, e => e.ActorId, u => u.Id, (e, users) => new { Entry = e, Users = users })
            .SelectMany(x => x.Users.DefaultIfEmpty(), (x, user) => new { x.Entry, User = user })
            .OrderByDescending(x => x.Entry.OccurredAt).ThenByDescending(x => x.Entry.Id)
            .Select(x => new AuditEntryDto(
                x.Entry.Id, x.Entry.OccurredAt, x.Entry.Action, x.Entry.ActorId,
                x.User == null ? null : x.User.DisplayName, x.User == null ? null : x.User.Email,
                x.Entry.SubjectId, x.Entry.Details, x.Entry.IpAddress))
            .ToListAsync(cancellationToken);

        return new PagedResult<AuditEntryDto>(items, query.Page, query.PageSize, total);
    }
}
