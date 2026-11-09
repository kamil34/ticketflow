using Microsoft.AspNetCore.Identity;
using TicketFlow.Domain.Users;

namespace TicketFlow.Infrastructure.Auth;

/// <summary>Reuses ASP.NET Core Identity's PBKDF2 hasher without pulling in the full Identity stack.</summary>
internal sealed class PasswordHasher : Application.Abstractions.IPasswordHasher
{
    private static readonly User DummyUser = User.Create("dummy@invalid", "dummy", UserRole.Customer, DateTimeOffset.UnixEpoch);

    private readonly PasswordHasher<User> _hasher = new();
    private readonly string _dummyHash;

    public PasswordHasher() => _dummyHash = _hasher.HashPassword(DummyUser, Guid.NewGuid().ToString());

    public string Hash(User user, string password) => _hasher.HashPassword(user, password);

    public bool Verify(User? user, string password)
    {
        if (user is null)
        {
            // Burn the same CPU time as a real check so unknown e-mails are not distinguishable by latency.
            _hasher.VerifyHashedPassword(DummyUser, _dummyHash, password);
            return false;
        }

        return _hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;
    }
}
