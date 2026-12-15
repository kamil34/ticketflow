using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Users;

public sealed class User : AggregateRoot
{
    public const int EmailMaxLength = 256;
    public const int DisplayNameMaxLength = 100;

    /// <summary>One reset e-mail per user per this long - stops a stranger from flooding someone's inbox.</summary>
    public static readonly TimeSpan PasswordResetCooldown = TimeSpan.FromMinutes(2);

    private const string DeletedEmailDomain = "@deleted.invalid";

    public static readonly TimeSpan EmailVerificationCooldown = TimeSpan.FromMinutes(2);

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
    public DateTimeOffset? PasswordResetRequestedAt { get; private set; }

    /// <summary>Set once the account was deleted: what is left is an anonymous owner of past reservations.</summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>When the owner proved to read this mailbox. Null: anyone could have typed the address.</summary>
    public DateTimeOffset? EmailVerifiedAt { get; private set; }
    public DateTimeOffset? EmailVerificationRequestedAt { get; private set; }

    /// <summary>xmin: two reset requests at the same moment can't both pass the cooldown.</summary>
    public uint Version { get; private set; }

    public static User Create(string email, string displayName, UserRole role, DateTimeOffset now) =>
        new(Guid.CreateVersion7(), NormalizeEmail(email), displayName.Trim(), role, now);

    /// <summary>The first password of a new account.</summary>
    public void SetPasswordHash(string passwordHash) => PasswordHash = passwordHash;

    /// <summary>Another password, changed or reset: the owner is told by e-mail.</summary>
    public void ChangePasswordHash(string passwordHash, DateTimeOffset now)
    {
        PasswordHash = passwordHash;
        Raise(new PasswordChangedDomainEvent(Id, now));
    }

    public void Rename(string displayName) => DisplayName = displayName.Trim();

    /// <summary>
    /// Asks for a reset e-mail (the worker creates the token and sends it). Returns false - and does nothing - within
    /// <see cref="PasswordResetCooldown"/> of the previous request.
    /// </summary>
    public bool RequestPasswordReset(DateTimeOffset now)
    {
        if (PasswordResetRequestedAt is { } last && now < last + PasswordResetCooldown)
        {
            return false;
        }

        PasswordResetRequestedAt = now;
        Raise(new PasswordResetRequestedDomainEvent(Id, now));
        return true;
    }

    /// <summary>Asks for a confirmation e-mail. Returns false when there is nothing to do, or within the cooldown.</summary>
    public bool RequestEmailVerification(DateTimeOffset now)
    {
        if (EmailVerifiedAt is not null || (EmailVerificationRequestedAt is { } last && now < last + EmailVerificationCooldown))
        {
            return false;
        }

        EmailVerificationRequestedAt = now;
        Raise(new EmailVerificationRequestedDomainEvent(Id, now));
        return true;
    }

    /// <summary>
    /// Removes everything personal. The row stays, because reservations and tickets (the venue's books) point to it.
    /// An empty hash matches no password.
    /// </summary>
    public void Delete(DateTimeOffset now)
    {
        Email = $"deleted-{Id:N}{DeletedEmailDomain}";
        DisplayName = "Deleted account";
        PasswordHash = string.Empty;
        EmailVerifiedAt = null;
        EmailVerificationRequestedAt = null;
        PasswordResetRequestedAt = null;
        DeletedAt = now;
    }

    /// <summary>".invalid" never resolves (RFC 2606): such an address can't receive mail, and nobody may register it.</summary>
    public static bool IsDeletedAddress(string email) => NormalizeEmail(email).EndsWith(DeletedEmailDomain, StringComparison.Ordinal);

    /// <summary>Signed in with a browser the account hasn't used before: the owner is told by e-mail.</summary>
    public void SignedInOnNewDevice(Guid sessionTokenId, DateTimeOffset now) =>
        Raise(new NewDeviceSignInDomainEvent(Id, sessionTokenId, now));

    public void VerifyEmail(DateTimeOffset now) => EmailVerifiedAt ??= now;

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();
}

public static class UserErrors
{
    public static Error TooManyAttempts(TimeSpan retryAfter) =>
        Error.TooManyRequests("User.TooManyAttempts", "Too many failed attempts for this account. Try again later or reset the password.") with
        {
            Metadata = new Dictionary<string, object?> { ["retryAfterSeconds"] = (int)Math.Ceiling(retryAfter.TotalSeconds) },
        };

    public static readonly Error EmailTaken = Error.Conflict("User.EmailTaken", "An account with this email already exists.");
    public static readonly Error ConcurrentUpdate = Error.Conflict("User.ConcurrentUpdate", "The account was changed at the same moment. Please try again.");
    public static readonly Error InvalidCredentials = Error.Unauthorized("User.InvalidCredentials", "Invalid email or password.");
}

public sealed record PasswordResetRequestedDomainEvent(Guid UserId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record PasswordChangedDomainEvent(Guid UserId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record EmailVerificationRequestedDomainEvent(Guid UserId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record NewDeviceSignInDomainEvent(Guid UserId, Guid SessionTokenId, DateTimeOffset OccurredAt) : IDomainEvent;
