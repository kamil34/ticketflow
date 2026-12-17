using System.Globalization;
using System.Net;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Audit;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Audit;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Auth;

internal static class PasswordRules
{
    /// <summary>The same rules for registration and password reset.</summary>
    public static IRuleBuilderOptions<T, string> PasswordPolicy<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MinimumLength(8).MaximumLength(128)
            .Matches("[A-Z]").WithMessage("Password must contain an uppercase letter.")
            .Matches("[0-9]").WithMessage("Password must contain a digit.");
}

// ---------- 1. Request (API) ----------

public sealed record RequestPasswordResetCommand(string Email);

public sealed class RequestPasswordResetCommandValidator : AbstractValidator<RequestPasswordResetCommand>
{
    public RequestPasswordResetCommandValidator() =>
        RuleFor(x => x.Email).NotEmpty().MaximumLength(User.EmailMaxLength);
}

/// <summary>
/// Always succeeds, whether the account exists or not, so the endpoint can't be used to find out who has an account.
/// For an existing account it only records the request; the token and the e-mail are made by the worker
/// (<see cref="SendPasswordResetEmailCommand"/>), so the API never sees the raw token.
/// </summary>
internal sealed class RequestPasswordResetCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<RequestPasswordResetCommand, bool>
{
    public async Task<Result<bool>> Handle(RequestPasswordResetCommand command, CancellationToken cancellationToken)
    {
        var email = User.NormalizeEmail(command.Email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken);
        if (user is null || !user.RequestPasswordReset(clock.GetUtcNow()))
        {
            return true; // unknown account, or another request a moment ago - same answer either way
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken); // + PasswordResetRequested in the outbox
        }
        catch (DbUpdateConcurrencyException)
        {
            // Two requests at the same moment: one of them is enough.
        }

        return true;
    }
}

// ---------- 2. Send (worker, on PasswordResetRequested) ----------

public sealed record SendPasswordResetEmailCommand(Guid UserId);

internal sealed class SendPasswordResetEmailCommandHandler(
    IAppDbContext db,
    IEmailSender emailSender,
    EmailTime time,
    IOptions<AppOptions> options,
    TimeProvider clock) : ICommandHandler<SendPasswordResetEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendPasswordResetEmailCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == command.UserId && u.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return false;
        }

        // Only the newest link works: older unused ones are removed.
        await db.PasswordResetTokens.Where(t => t.UserId == user.Id && t.UsedAt == null).ExecuteDeleteAsync(cancellationToken);

        var now = clock.GetUtcNow();
        var token = RefreshTokenSecret.Generate(); // 256 random bits
        db.PasswordResetTokens.Add(PasswordResetToken.Issue(user.Id, RefreshTokenSecret.Hash(token), now));
        await db.SaveChangesAsync(cancellationToken);

        var link = $"{options.Value.PublicWebUrl.TrimEnd('/')}/reset-password#token={Uri.EscapeDataString(token)}";
        var body = string.Create(CultureInfo.InvariantCulture, $"""
            <p>Hi {WebUtility.HtmlEncode(user.DisplayName)},</p>
            <p>Someone (hopefully you) asked to reset the password of your TicketFlow account.
            <a href="{WebUtility.HtmlEncode(link)}">Choose a new password</a> - the link works once and expires at
            {time.Format(now + PasswordResetToken.Lifetime)}.</p>
            <p>If it wasn't you, ignore this e-mail: your password stays as it is.</p>
            """);

        // In the inbox transaction: if sending fails, the token is rolled back and the message retried.
        await emailSender.SendAsync(user.Email, "Reset your TicketFlow password", body, cancellationToken);
        return true;
    }
}

// ---------- 3. Reset (API) ----------

public sealed record ResetPasswordCommand(string Token, string NewPassword);

public sealed class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(100);
        RuleFor(x => x.NewPassword).PasswordPolicy();
    }
}

internal sealed class ResetPasswordCommandHandler(
    IAppDbContext db,
    IPasswordHasher passwordHasher,
    ILoginThrottle throttle,
    AuditTrail audit,
    TimeProvider clock) : ICommandHandler<ResetPasswordCommand, bool>
{
    public async Task<Result<bool>> Handle(ResetPasswordCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var hash = RefreshTokenSecret.Hash(command.Token);

        // One transaction: claiming the link, the new password and ending the sessions happen together or not at all.
        await using var transaction = await db.BeginTransactionAsync(cancellationToken);

        // Claim the token with a single conditional UPDATE: of two requests with the same link only one can win.
        var claimed = await db.PasswordResetTokens
            .Where(t => t.TokenHash == hash && t.UsedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);
        if (claimed == 0)
        {
            return PasswordResetErrors.InvalidToken;
        }

        var userId = await db.PasswordResetTokens.Where(t => t.TokenHash == hash).Select(t => t.UserId).SingleAsync(cancellationToken);
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        user.ChangePasswordHash(passwordHasher.Hash(user, command.NewPassword), now);
        user.VerifyEmail(now); // the link came from this mailbox
        if (user.Role != UserRole.Customer)
        {
            audit.Record(user.Id, AuditActions.PasswordReset, null, user.Role.ToString());
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return UserErrors.ConcurrentUpdate; // rolled back: the link still works
        }

        await db.PasswordResetTokens.Where(t => t.UserId == userId && t.UsedAt == null).ExecuteDeleteAsync(cancellationToken);

        // Whoever knew the old password may also hold a session: end all of them.
        await db.RefreshTokens
            .Where(t => t.UserId == userId)
            .RevokeAllAsync(now, cancellationToken);

        // The way out for an owner whose sign-in someone keeps blocked.
        await throttle.ClearAsync(user.Email, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
