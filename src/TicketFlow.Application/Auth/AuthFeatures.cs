using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Auth;

public sealed record UserDto(Guid Id, string Email, string DisplayName, UserRole Role);

public sealed record AuthResponse(string AccessToken, DateTimeOffset ExpiresAt, UserDto User);

// ---------- Register ----------

public sealed record RegisterCommand(string Email, string Password, string DisplayName);

public sealed class RegisterCommandValidator : AbstractValidator<RegisterCommand>
{
    public RegisterCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(User.EmailMaxLength);
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(User.DisplayNameMaxLength);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128)
            .Matches("[A-Z]").WithMessage("Password must contain an uppercase letter.")
            .Matches("[0-9]").WithMessage("Password must contain a digit.");
    }
}

internal sealed class RegisterCommandHandler(
    IAppDbContext db,
    IPasswordHasher passwordHasher,
    ITokenService tokenService,
    TimeProvider clock) : ICommandHandler<RegisterCommand, AuthResponse>
{
    public async Task<Result<AuthResponse>> Handle(RegisterCommand command, CancellationToken cancellationToken)
    {
        var email = User.NormalizeEmail(command.Email);
        if (await db.Users.AnyAsync(u => u.Email == email, cancellationToken))
        {
            return UserErrors.EmailTaken;
        }

        var user = User.Create(email, command.DisplayName, UserRole.Customer, clock.GetUtcNow());
        user.SetPasswordHash(passwordHasher.Hash(user, command.Password));

        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            return UserErrors.EmailTaken; // lost a race with a concurrent registration of the same e-mail
        }

        return AuthResponseFactory.Create(user, tokenService);
    }
}

// ---------- Login ----------

public sealed record LoginCommand(string Email, string Password);

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty();
        RuleFor(x => x.Password).NotEmpty();
    }
}

internal sealed class LoginCommandHandler(
    IAppDbContext db,
    IPasswordHasher passwordHasher,
    ITokenService tokenService) : ICommandHandler<LoginCommand, AuthResponse>
{
    public async Task<Result<AuthResponse>> Handle(LoginCommand command, CancellationToken cancellationToken)
    {
        var email = User.NormalizeEmail(command.Email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken);

        // Same error and (roughly) same timing for unknown email and wrong password - no account enumeration.
        if (!passwordHasher.Verify(user, command.Password) || user is null)
        {
            return UserErrors.InvalidCredentials;
        }

        return AuthResponseFactory.Create(user, tokenService);
    }
}

internal static class AuthResponseFactory
{
    public static AuthResponse Create(User user, ITokenService tokenService)
    {
        var token = tokenService.CreateToken(user);
        return new AuthResponse(token.Token, token.ExpiresAt, new UserDto(user.Id, user.Email, user.DisplayName, user.Role));
    }
}
