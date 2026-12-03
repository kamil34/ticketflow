using TicketFlow.Domain.Users;

namespace TicketFlow.UnitTests.Domain;

public class PasswordResetTests
{
    [Fact]
    public void RequestPasswordReset_RaisesTheEvent_ButNotAgainWithinTheCooldown()
    {
        var user = User.Create("a@test.local", "A", UserRole.Customer, TestData.Now);

        var first = user.RequestPasswordReset(TestData.Now);
        var tooSoon = user.RequestPasswordReset(TestData.Now + User.PasswordResetCooldown - TimeSpan.FromSeconds(1));
        var later = user.RequestPasswordReset(TestData.Now + User.PasswordResetCooldown);

        Assert.True(first);
        Assert.False(tooSoon);
        Assert.True(later);
        Assert.Equal(2, user.DomainEvents.OfType<PasswordResetRequestedDomainEvent>().Count());
    }

    [Fact]
    public void Issue_ExpiresAfterTheLifetime_AndIsUnused()
    {
        var token = PasswordResetToken.Issue(Guid.NewGuid(), new string('a', 64), TestData.Now);

        Assert.Equal(TestData.Now + PasswordResetToken.Lifetime, token.ExpiresAt);
        Assert.Null(token.UsedAt);
    }
}
