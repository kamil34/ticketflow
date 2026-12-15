using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Audit;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Audit;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Auth;

public sealed record UserDto(Guid Id, string Email, string DisplayName, UserRole Role, bool EmailVerified)
{
    internal static UserDto From(User user) => new(user.Id, user.Email, user.DisplayName, user.Role, user.EmailVerifiedAt is not null);
}

public sealed record AuthResponse(string AccessToken, DateTimeOffset ExpiresAt, UserDto User);

/// <summary>
/// Outcome of a sign-in or refresh: the JSON body for the client plus, when one was issued, the new refresh token.
/// The API layer puts the refresh token into an httpOnly cookie - it never appears in a response body.
/// </summary>
public sealed record AuthSession(AuthResponse Response, IssuedRefreshToken? RefreshToken);

public sealed record IssuedRefreshToken(string Token, DateTimeOffset ExpiresAt);

// ---------- Register ----------

public sealed record RegisterCommand(string Email, string Password, string DisplayName);

public sealed class RegisterCommandValidator : AbstractValidator<RegisterCommand>
{
    public RegisterCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(User.EmailMaxLength)
            .Must(email => email is null || !User.IsDeletedAddress(email)).WithMessage("This e-mail address can't be used.");
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(User.DisplayNameMaxLength)
            .Must(name => name is null || !name.Any(char.IsControl))
            .WithMessage("Display name must not contain line breaks or other control characters."); // it goes into e-mails
        RuleFor(x => x.Password).PasswordPolicy();
    }
}

internal sealed class RegisterCommandHandler(
    IAppDbContext db,
    IPasswordHasher passwordHasher,
    ITokenService tokenService,
    IClientContext client,
    IOptions<RefreshTokenOptions> refreshOptions,
    TimeProvider clock) : ICommandHandler<RegisterCommand, AuthSession>
{
    public async Task<Result<AuthSession>> Handle(RegisterCommand command, CancellationToken cancellationToken)
    {
        var email = User.NormalizeEmail(command.Email);
        if (await db.Users.AnyAsync(u => u.Email == email, cancellationToken))
        {
            return UserErrors.EmailTaken;
        }

        var user = User.Create(email, command.DisplayName, UserRole.Customer, clock.GetUtcNow());
        user.SetPasswordHash(passwordHasher.Hash(user, command.Password));

        user.RequestEmailVerification(clock.GetUtcNow());
        db.Users.Add(user);
        var refreshToken = AuthSessionFactory.StartFamily(db, user, client, refreshOptions.Value, clock.GetUtcNow()); // same transaction
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            return UserErrors.EmailTaken; // lost a race with a concurrent registration of the same e-mail
        }

        return AuthSessionFactory.Create(user, tokenService, refreshToken);
    }
}

// ---------- Login ----------

public sealed record LoginCommand(string Email, string Password);

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(User.EmailMaxLength);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128); // no hashing of megabyte "passwords"
    }
}

internal sealed class LoginCommandHandler(
    IAppDbContext db,
    IPasswordHasher passwordHasher,
    ITokenService tokenService,
    IClientContext client,
    IOptions<RefreshTokenOptions> refreshOptions,
    ILoginThrottle throttle,
    AuditTrail audit,
    TimeProvider clock) : ICommandHandler<LoginCommand, AuthSession>
{
    public async Task<Result<AuthSession>> Handle(LoginCommand command, CancellationToken cancellationToken)
    {
        var email = User.NormalizeEmail(command.Email);
        if (await throttle.BeginAttemptAsync(email, cancellationToken) is { } blockedFor)
        {
            return UserErrors.TooManyAttempts(blockedFor); // also for the right password: no hint that it was right
        }

        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken);

        // Same error and (roughly) same timing for unknown email and wrong password - no account enumeration.
        if (!passwordHasher.Verify(user, command.Password) || user is null)
        {
            return UserErrors.InvalidCredentials;
        }

        // The password may be changed right now, ending every session: don't start one with the old password after that.
        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        if (await db.LockPasswordHashAsync(user.Id, cancellationToken) != user.PasswordHash)
        {
            return UserErrors.InvalidCredentials;
        }

        if (user.Role != UserRole.Customer)
        {
            audit.Record(user.Id, AuditActions.SignedIn, null, user.Role.ToString());
        }

        // A browser none of the account's sessions used (they are kept 30 days after they end). Also when there is no session
        // at all: registering starts one, so that is an account nobody used for a month - the sign-in most worth knowing about.
        var userAgent = RefreshToken.CleanUserAgent(client.UserAgent);
        var newDevice = !await db.RefreshTokens.AnyAsync(t => t.UserId == user.Id && t.UserAgent == userAgent, cancellationToken);

        var now = clock.GetUtcNow();
        var (refreshToken, tokenId) = AuthSessionFactory.StartFamilyWithId(db, user, client, refreshOptions.Value, now);
        if (newDevice)
        {
            user.SignedInOnNewDevice(tokenId, now);
        }

        await db.SaveChangesAsync(cancellationToken);
        await throttle.ClearAsync(email, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return AuthSessionFactory.Create(user, tokenService, refreshToken);
    }
}

internal static class AuthSessionFactory
{
    /// <summary>Adds the first token of a new family to the context (the caller saves) and returns its plaintext.</summary>
    public static IssuedRefreshToken StartFamily(IAppDbContext db, User user, IClientContext client, RefreshTokenOptions options, DateTimeOffset now) =>
        StartFamilyWithId(db, user, client, options, now).Token;

    public static (IssuedRefreshToken Token, Guid TokenId) StartFamilyWithId(
        IAppDbContext db, User user, IClientContext client, RefreshTokenOptions options, DateTimeOffset now)
    {
        var secret = RefreshTokenSecret.Generate();
        var token = RefreshToken.Issue(user.Id, RefreshTokenSecret.Hash(secret), now, options.Lifetime, client.IpAddress, client.UserAgent);
        db.RefreshTokens.Add(token);
        return (new IssuedRefreshToken(secret, token.ExpiresAt), token.Id);
    }

    public static AuthSession Create(User user, ITokenService tokenService, IssuedRefreshToken? refreshToken)
    {
        var token = tokenService.CreateToken(user);
        var response = new AuthResponse(token.Token, token.ExpiresAt, UserDto.From(user));
        return new AuthSession(response, refreshToken);
    }
}
