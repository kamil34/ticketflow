using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Auth;

/// <summary>One signed-in device (refresh token family) of the current user.</summary>
/// <param name="Id">The token family: stays the same however often the session is refreshed. Not a secret, it opens nothing.</param>
/// <param name="LastUsedAt">The last refresh, so up to one access token lifetime behind.</param>
public sealed record SessionDto(
    Guid Id, DateTimeOffset SignedInAt, DateTimeOffset LastUsedAt, string? IpAddress, string? UserAgent, bool IsCurrent);

/// <summary>Where the current user is signed in, this browser first, then the most recently used.</summary>
/// <param name="RefreshToken">This browser's refresh cookie, to mark its session.</param>
public sealed record GetSessionsQuery(string? RefreshToken);

internal sealed class GetSessionsQueryHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IQueryHandler<GetSessionsQuery, IReadOnlyList<SessionDto>>
{
    /// <summary>More than anyone looks through; "log out everywhere" ends the rest as well.</summary>
    private const int Limit = 50;

    public async Task<Result<IReadOnlyList<SessionDto>>> Handle(GetSessionsQuery query, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var currentFamily = await db.FamilyOfAsync(query.RefreshToken, currentUser.UserId, cancellationToken);

        return await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == currentUser.UserId && t.RevokedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.FamilyId == currentFamily).ThenByDescending(t => t.CreatedAt)
            .Take(Limit)
            .Select(t => new SessionDto(
                t.FamilyId,
                db.RefreshTokens.Where(first => first.FamilyId == t.FamilyId).Min(first => first.CreatedAt),
                t.CreatedAt, t.CreatedByIp, t.UserAgent, t.FamilyId == currentFamily))
            .ToListAsync(cancellationToken);
    }
}

public sealed record EndSessionCommand(Guid SessionId);

/// <summary>Ends one session of the current user. An access token it already has works until it expires (15 minutes at most).</summary>
internal sealed class EndSessionCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<EndSessionCommand, int>
{
    public async Task<Result<int>> Handle(EndSessionCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var ended = await db.RefreshTokens
            .Where(t => t.FamilyId == command.SessionId && t.UserId == currentUser.UserId && t.ExpiresAt > now)
            .RevokeAllAsync(now, cancellationToken);
        return ended > 0 ? ended : RefreshTokenErrors.SessionNotFound;
    }
}
