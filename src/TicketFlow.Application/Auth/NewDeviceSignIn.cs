using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Application.Auth;

/// <summary>Worker, on NewDeviceSignIn. Returns false when there is nothing to tell any more (account or session gone).</summary>
public sealed record SendNewDeviceEmailCommand(Guid UserId, Guid SessionTokenId);

internal sealed class SendNewDeviceEmailCommandHandler(
    IAppDbContext db,
    IEmailSender emailSender,
    EmailTime time,
    IOptions<AppOptions> options) : ICommandHandler<SendNewDeviceEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendNewDeviceEmailCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == command.UserId && u.DeletedAt == null, cancellationToken);
        var session = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.Id == command.SessionTokenId && t.UserId == command.UserId)
            .Select(t => new { t.CreatedAt, t.CreatedByIp, t.UserAgent })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null || session is null)
        {
            return false;
        }

        var site = options.Value.PublicWebUrl.TrimEnd('/');
        var from = session.CreatedByIp is { } ip ? $", from {WebUtility.HtmlEncode(ip)}" : "";
        var body = string.Create(CultureInfo.InvariantCulture, $"""
            <p>Hi {WebUtility.HtmlEncode(user.DisplayName)},</p>
            <p>Your TicketFlow account was signed in to on {DeviceNames.Describe(session.UserAgent)}{from}, at
            {time.Format(session.CreatedAt)}. It's the first sign-in from this browser.</p>
            <p>If it was you, there is nothing to do. If it wasn't, <a href="{WebUtility.HtmlEncode(site)}/forgot-password">set a new
            password</a> right away: that signs out every device. You can also see and sign out single devices on
            <a href="{WebUtility.HtmlEncode(site)}/account">your account page</a>.</p>
            """);

        await emailSender.SendAsync(user.Email, "New sign-in to your TicketFlow account", body, cancellationToken);
        return true;
    }
}
