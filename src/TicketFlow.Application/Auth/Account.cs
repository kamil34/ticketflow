using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Audit;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Audit;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Auth;

public static class AccountErrors
{
    /// <summary>400, not 401: the user is signed in, only the typed password is wrong (a 401 would log the web app out).</summary>
    public static readonly Error WrongPassword = Error.Validation("Account.WrongPassword", "The current password is not correct.");

    /// <summary>An access token of a deleted account is still valid for a few minutes; 401 makes the web app sign out.</summary>
    public static readonly Error Deleted = Error.Unauthorized("Account.Deleted", "This account has been deleted.");
    public static readonly Error NotDeletable = Error.Forbidden("Account.NotDeletable", "Staff and admin accounts can't be deleted here.");
    public static readonly Error HasPendingReservations = Error.Conflict(
        "Account.HasPendingReservations", "Pay for or cancel your pending reservations first.");
    public static readonly Error HasUpcomingTickets = Error.Conflict(
        "Account.HasUpcomingTickets", "You have tickets for upcoming events. Pass them on first, or wait until after the event.");
    public static readonly Error HasOpenPayments = Error.Conflict(
        "Account.HasOpenPayments", "Tickets or a refund of yours are still being processed. Try again later.");
}

// ---------- Profile ----------

public sealed record UpdateProfileCommand(string DisplayName);

public sealed class UpdateProfileCommandValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileCommandValidator() =>
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(User.DisplayNameMaxLength)
            .Must(name => name is null || !name.Any(char.IsControl))
            .WithMessage("Display name must not contain line breaks or other control characters."); // it goes into e-mails
}

internal sealed class UpdateProfileCommandHandler(IAppDbContext db, ICurrentUser currentUser)
    : ICommandHandler<UpdateProfileCommand, UserDto>
{
    public async Task<Result<UserDto>> Handle(UpdateProfileCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == currentUser.UserId && u.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return AccountErrors.Deleted;
        }

        user.Rename(command.DisplayName);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return UserErrors.ConcurrentUpdate;
        }

        return UserDto.From(user);
    }
}

// ---------- Change password ----------

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).PasswordPolicy();
    }
}

/// <summary>Changes the password and signs out every other device.</summary>
/// <param name="RefreshToken">This browser's refresh cookie, if any - its session is the one that stays.</param>
public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword, string? RefreshToken);

public sealed record PasswordChangedDto(int EndedSessions);

/// <summary>
/// Needs the current password (a stolen access token alone can't take the account over). Ends every other session:
/// whoever knew the old password may be signed in somewhere.
/// </summary>
internal sealed class ChangePasswordCommandHandler(
    IAppDbContext db,
    ICurrentUser currentUser,
    IPasswordHasher passwordHasher,
    ILoginThrottle throttle,
    AuditTrail audit,
    TimeProvider clock) : ICommandHandler<ChangePasswordCommand, PasswordChangedDto>
{
    public async Task<Result<PasswordChangedDto>> Handle(ChangePasswordCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == currentUser.UserId && u.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return AccountErrors.Deleted;
        }

        if (await throttle.BeginAttemptAsync(user.Email, cancellationToken) is { } blockedFor)
        {
            return UserErrors.TooManyAttempts(blockedFor); // a stolen access token must not be a way to guess the password
        }

        if (!passwordHasher.Verify(user, command.CurrentPassword))
        {
            return AccountErrors.WrongPassword;
        }

        var now = clock.GetUtcNow();
        user.ChangePasswordHash(passwordHasher.Hash(user, command.NewPassword), now);
        if (user.Role != UserRole.Customer)
        {
            audit.Record(user.Id, AuditActions.PasswordChanged, null, user.Role.ToString());
        }

        // New password and ending the other sessions together, or not at all.
        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return UserErrors.ConcurrentUpdate; // e.g. the password was reset meanwhile: the one checked above is no longer it
        }

        // A reset link from before would undo this change.
        await db.PasswordResetTokens.Where(t => t.UserId == user.Id && t.UsedAt == null).ExecuteDeleteAsync(cancellationToken);

        var currentFamily = await db.FamilyOfAsync(command.RefreshToken, user.Id, cancellationToken);
        var ended = await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null && t.FamilyId != currentFamily)
            .Select(t => t.FamilyId)
            .Distinct()
            .CountAsync(cancellationToken);
        await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.FamilyId != currentFamily)
            .RevokeAllAsync(now, cancellationToken);

        await throttle.ClearAsync(user.Email, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PasswordChangedDto(ended);
    }
}

// ---------- Log out everywhere ----------

public sealed record LogoutEverywhereCommand;

internal sealed class LogoutEverywhereCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<LogoutEverywhereCommand, int>
{
    public async Task<Result<int>> Handle(LogoutEverywhereCommand command, CancellationToken cancellationToken) =>
        await db.RefreshTokens
            .Where(t => t.UserId == currentUser.UserId)
            .RevokeAllAsync(clock.GetUtcNow(), cancellationToken);
}
