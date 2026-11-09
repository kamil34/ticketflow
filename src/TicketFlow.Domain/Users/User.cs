using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Users;

public sealed class User : Entity
{
    public const int EmailMaxLength = 256;
    public const int DisplayNameMaxLength = 100;

    private User(Guid id, string email, string displayName, UserRole role, DateTimeOffset createdAt) : base(id)
    {
        Email = email;
        DisplayName = displayName;
        Role = role;
        CreatedAt = createdAt;
    }

    private User() { }

    public string Email { get; private set; } = null!;
    public string DisplayName { get; private set; } = null!;
    public string PasswordHash { get; private set; } = string.Empty;
    public UserRole Role { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static User Create(string email, string displayName, UserRole role, DateTimeOffset now) =>
        new(Guid.CreateVersion7(), NormalizeEmail(email), displayName.Trim(), role, now);

    public void SetPasswordHash(string passwordHash) => PasswordHash = passwordHash;

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();
}

public static class UserErrors
{
    public static readonly Error EmailTaken = Error.Conflict("User.EmailTaken", "An account with this email already exists.");
    public static readonly Error InvalidCredentials = Error.Unauthorized("User.InvalidCredentials", "Invalid email or password.");
}
