using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Application.Auth;

/// <summary>Worker, on PasswordChanged. Returns false when the account is gone.</summary>
public sealed record SendPasswordChangedEmailCommand(Guid UserId, DateTimeOffset ChangedAt);

internal sealed class SendPasswordChangedEmailCommandHandler(
    IAppDbContext db,
    IEmailSender emailSender,
    EmailTime time,
    IOptions<AppOptions> options) : ICommandHandler<SendPasswordChangedEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendPasswordChangedEmailCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == command.UserId && u.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return false;
        }

        var link = $"{options.Value.PublicWebUrl.TrimEnd('/')}/forgot-password";
        var body = string.Create(CultureInfo.InvariantCulture, $"""
            <p>Hi {WebUtility.HtmlEncode(user.DisplayName)},</p>
            <p>The password of your TicketFlow account was changed at {time.Format(command.ChangedAt)}, and other devices
            were signed out.</p>
            <p>If it was you, there is nothing to do. If it wasn't,
            <a href="{WebUtility.HtmlEncode(link)}">set a new password</a> right away: that signs out everyone else.</p>
            """);

        await emailSender.SendAsync(user.Email, "Your TicketFlow password was changed", body, cancellationToken);
        return true;
    }
}
