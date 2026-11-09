using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Abstractions;

public interface ICurrentUser
{
    Guid UserId { get; }
    bool IsAdmin { get; }
}

public interface IPasswordHasher
{
    string Hash(User user, string password);
    /// <summary>Pass null for an unknown user: a dummy hash is still verified so response time does not reveal whether the account exists.</summary>
    bool Verify(User? user, string password);
}

public interface ITokenService
{
    AccessToken CreateToken(User user);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken);
}
