using TicketFlow.Domain.Users;

namespace TicketFlow.UnitTests.Domain;

public class RefreshTokenTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private static readonly DateTimeOffset SessionEnd = Now.AddDays(30);

    [Fact]
    public void Rotate_RevokesTokenAndIssuesSuccessorInSameFamily()
    {
        var token = RefreshToken.Issue(Guid.NewGuid(), "hash-1", Now, Lifetime, "10.0.0.1", null);

        var successor = token.Rotate("hash-2", Now.AddMinutes(15), Lifetime, SessionEnd, "10.0.0.2", null);

        Assert.Equal(Now.AddMinutes(15), token.RevokedAt);
        Assert.Equal(successor.Id, token.ReplacedByTokenId);
        Assert.Equal(token.FamilyId, successor.FamilyId);
        Assert.Equal(token.UserId, successor.UserId);
        Assert.True(successor.IsActive(Now.AddMinutes(15)));
        Assert.Equal(Now.AddMinutes(15).Add(Lifetime), successor.ExpiresAt);
    }

    [Fact]
    public void Rotate_RevokedOrExpiredToken_Throws()
    {
        var token = RefreshToken.Issue(Guid.NewGuid(), "hash-1", Now, Lifetime, null, null);
        token.Rotate("hash-2", Now, Lifetime, SessionEnd, null, null);

        Assert.Throws<InvalidOperationException>(() => token.Rotate("hash-3", Now, Lifetime, SessionEnd, null, null));

        var expired = RefreshToken.Issue(Guid.NewGuid(), "hash-4", Now, Lifetime, null, null);
        Assert.Throws<InvalidOperationException>(() => expired.Rotate("hash-5", Now.Add(Lifetime), Lifetime, SessionEnd, null, null));
    }

    [Fact]
    public void Rotate_NeverOutlivesTheSession()
    {
        var token = RefreshToken.Issue(Guid.NewGuid(), "hash-1", Now, Lifetime, null, null);
        var sessionEnd = Now.AddDays(3);

        Assert.Throws<InvalidOperationException>(() => token.Rotate("hash-2", sessionEnd, Lifetime, sessionEnd, null, null));
        Assert.Null(token.RevokedAt);
        Assert.Equal(sessionEnd, token.Rotate("hash-2", Now.AddDays(2), Lifetime, sessionEnd, null, null).ExpiresAt);
    }

    [Fact]
    public void WasRotatedWithin_DistinguishesConcurrentRefreshFromLateReplay()
    {
        var token = RefreshToken.Issue(Guid.NewGuid(), "hash-1", Now, Lifetime, null, null);
        token.Rotate("hash-2", Now, Lifetime, SessionEnd, null, null);
        var grace = TimeSpan.FromSeconds(10);

        Assert.True(token.WasRotatedWithin(grace, Now.AddSeconds(3)));
        Assert.False(token.WasRotatedWithin(grace, Now.AddMinutes(1)));
    }

    [Fact]
    public void Issue_StartsNewFamilyEachTime_AndTruncatesOverlongIp()
    {
        var userId = Guid.NewGuid();

        var a = RefreshToken.Issue(userId, "a", Now, Lifetime, new string('x', 100), null);
        var b = RefreshToken.Issue(userId, "b", Now, Lifetime, null, null);

        Assert.NotEqual(a.FamilyId, b.FamilyId);
        Assert.Equal(RefreshToken.IpAddressMaxLength, a.CreatedByIp!.Length);
        Assert.False(a.WasRotatedWithin(TimeSpan.FromHours(1), Now)); // never rotated
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Macintosh)", "Mozilla/5.0 (Macintosh)")]
    [InlineData("a\0b\r\nc", "abc")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void Issue_KeepsOnlyASafeUserAgent(string? sent, string? stored) =>
        Assert.Equal(stored, RefreshToken.Issue(Guid.NewGuid(), "hash", Now, Lifetime, null, sent).UserAgent);

    [Fact] // not a theory case: attribute arguments can't hold half of a surrogate pair
    public void Issue_ReplacesInvalidUnicodeInTheUserAgent() =>
        Assert.Equal("x\ufffdy", RefreshToken.Issue(Guid.NewGuid(), "hash", Now, Lifetime, null, "x\ud800y").UserAgent);

    [Fact]
    public void Issue_CutsALongUserAgent_WithoutSplittingACharacter()
    {
        var userAgent = RefreshToken.Issue(Guid.NewGuid(), "hash", Now, Lifetime, null, new string('a', 255) + "😀😀").UserAgent;

        Assert.Equal(new string('a', 255), userAgent);
    }
}
