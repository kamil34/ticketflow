using Microsoft.AspNetCore.SignalR;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Users;

namespace TicketFlow.Api.Auth;

internal sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid UserId =>
        Guid.TryParse(accessor.HttpContext?.User.FindFirst(AuthConstants.SubjectClaim)?.Value, out var id)
            ? id
            : throw new InvalidOperationException("No authenticated user in the current context.");

    public bool IsAdmin => accessor.HttpContext?.User.IsInRole(nameof(UserRole.Admin)) ?? false;
}

/// <summary>Lets the hub address a user (all their tabs/devices) by the JWT "sub" claim.</summary>
internal sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User.FindFirst(AuthConstants.SubjectClaim)?.Value;
}
