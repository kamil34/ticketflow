using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Auth;

public static class AccountErrors
{
    /// <summary>400, not 401: the user is signed in, only the typed password is wrong (a 401 would log the web app out).</summary>
    public static readonly Error WrongPassword = Error.Validation("Account.WrongPassword", "The current password is not correct.");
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
        var user = await db.Users.SingleAsync(u => u.Id == currentUser.UserId, cancellationToken);
        user.Rename(command.DisplayName);
        await db.SaveChangesAsync(cancellationToken);
        return new UserDto(user.Id, user.Email, user.DisplayName, user.Role);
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
    TimeProvider clock) : ICommandHandler<ChangePasswordCommand, PasswordChangedDto>
{
    public async Task<Result<PasswordChangedDto>> Handle(ChangePasswordCommand command, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleAsync(u => u.Id == currentUser.UserId, cancellationToken);
        if (!passwordHasher.Verify(user, command.CurrentPassword))
        {
            return AccountErrors.WrongPassword;
        }

        // New password and ending the other sessions together, or not at all.
        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        user.SetPasswordHash(passwordHasher.Hash(user, command.NewPassword));
        await db.SaveChangesAsync(cancellationToken);

        var currentFamily = await CurrentFamilyAsync(command.RefreshToken, user.Id, cancellationToken);
        var ended = await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null && t.FamilyId != currentFamily)
            .Select(t => t.FamilyId)
            .Distinct()
            .CountAsync(cancellationToken);
        await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null && t.FamilyId != currentFamily)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, clock.GetUtcNow()), cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return new PasswordChangedDto(ended);
    }

    /// <summary>The session family of this browser - only when the cookie belongs to the same user.</summary>
    private async Task<Guid> CurrentFamilyAsync(string? refreshToken, Guid userId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return Guid.Empty;
        }

        var hash = RefreshTokenSecret.Hash(refreshToken);
        return await db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.UserId == userId)
            .Select(t => t.FamilyId)
            .SingleOrDefaultAsync(cancellationToken);
    }
}

// ---------- Log out everywhere ----------

public sealed record LogoutEverywhereCommand;

internal sealed class LogoutEverywhereCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<LogoutEverywhereCommand, int>
{
    public async Task<Result<int>> Handle(LogoutEverywhereCommand command, CancellationToken cancellationToken) =>
        await db.RefreshTokens
            .Where(t => t.UserId == currentUser.UserId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, clock.GetUtcNow()), cancellationToken);
}
