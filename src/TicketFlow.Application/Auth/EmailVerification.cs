using System.Globalization;
using System.Net;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Auth;

// ---------- 1. Request (API): at registration, or again from the account page ----------

public sealed record RequestEmailVerificationCommand;

/// <summary>Succeeds also when nothing is sent: already confirmed, or one was sent a moment ago.</summary>
internal sealed class RequestEmailVerificationCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<RequestEmailVerificationCommand, bool>
{
    public async Task<Result<bool>> Handle(RequestEmailVerificationCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == currentUser.UserId && u.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return AccountErrors.Deleted;
        }

        if (!user.RequestEmailVerification(clock.GetUtcNow()))
        {
            return false;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken); // + EmailVerificationRequested in the outbox
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false; // two clicks at the same moment: one e-mail is enough
        }
    }
}

// ---------- 2. Send (worker, on EmailVerificationRequested) ----------

public sealed record SendEmailVerificationCommand(Guid UserId);

internal sealed class SendEmailVerificationCommandHandler(
    IAppDbContext db,
    IEmailSender emailSender,
    EmailTime time,
    IOptions<AppOptions> options,
    TimeProvider clock) : ICommandHandler<SendEmailVerificationCommand, bool>
{
    public async Task<Result<bool>> Handle(SendEmailVerificationCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == command.UserId, cancellationToken);
        if (user is null || user.EmailVerifiedAt is not null || user.DeletedAt is not null)
        {
            return false;
        }

        await db.EmailVerifications.Where(v => v.UserId == user.Id).ExecuteDeleteAsync(cancellationToken); // only the newest link works

        var now = clock.GetUtcNow();
        var token = RefreshTokenSecret.Generate(); // 256 random bits
        db.EmailVerifications.Add(EmailVerification.Issue(user.Id, RefreshTokenSecret.Hash(token), now));
        await db.SaveChangesAsync(cancellationToken);

        var link = $"{options.Value.PublicWebUrl.TrimEnd('/')}/verify-email#token={Uri.EscapeDataString(token)}";
        var body = string.Create(CultureInfo.InvariantCulture, $"""
            <p>Hi {WebUtility.HtmlEncode(user.DisplayName)},</p>
            <p>Please <a href="{WebUtility.HtmlEncode(link)}">confirm that this is your e-mail address</a>. You need to be signed in
            to your TicketFlow account; the link expires at {time.Format(now + EmailVerification.Lifetime)}.</p>
            <p>If you didn't create an account, ignore this e-mail: without you the address stays unconfirmed.</p>
            """);

        // In the inbox transaction: if sending fails, the token is rolled back and the message retried.
        await emailSender.SendAsync(user.Email, "Confirm your e-mail address", body, cancellationToken);
        return true;
    }
}

// ---------- 3. Confirm (API) ----------

public sealed record VerifyEmailCommand(string Token);

public sealed class VerifyEmailCommandValidator : AbstractValidator<VerifyEmailCommand>
{
    public VerifyEmailCommandValidator() => RuleFor(x => x.Token).NotEmpty().MaximumLength(100);
}

/// <summary>
/// Needs the link and a session of the same account. With the link alone, someone who registered with a stranger's address
/// would only have to wait for the stranger to click it.
/// </summary>
internal sealed class VerifyEmailCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<VerifyEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(VerifyEmailCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var hash = RefreshTokenSecret.Hash(command.Token);

        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        var used = await db.EmailVerifications
            .Where(v => v.UserId == currentUser.UserId && v.TokenHash == hash && v.ExpiresAt > now)
            .ExecuteDeleteAsync(cancellationToken);
        if (used == 0)
        {
            return EmailVerificationErrors.InvalidToken;
        }

        await db.Users
            .Where(u => u.Id == currentUser.UserId && u.EmailVerifiedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailVerifiedAt, now), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
