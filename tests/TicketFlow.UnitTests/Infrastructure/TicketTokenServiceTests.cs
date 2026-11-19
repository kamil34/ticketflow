using System.Buffers.Text;
using Microsoft.Extensions.Options;
using TicketFlow.Infrastructure.Tickets;

namespace TicketFlow.UnitTests.Infrastructure;

public class TicketTokenServiceTests
{
    private const string Key = "unit-test-ticket-signing-key-0123456789";

    private static readonly Guid TicketId = Guid.CreateVersion7();
    private static readonly Guid EventId = Guid.CreateVersion7();

    private static TicketTokenService CreateService(string key = Key) =>
        new(Options.Create(new TicketTokenOptions { SigningKey = key }));

    [Fact]
    public void CreatedToken_Validates_AndCarriesTicketAndEvent()
    {
        var service = CreateService();

        var token = service.CreateToken(TicketId, EventId);

        Assert.True(service.TryValidate(token, out var claims));
        Assert.Equal(TicketId, claims.TicketId);
        Assert.Equal(EventId, claims.EventId);
    }

    [Fact]
    public void Token_IsCompactAndUrlSafe()
    {
        var token = CreateService().CreateToken(TicketId, EventId);

        Assert.Equal(67, token.Length); // 44 (33-byte payload) + "." + 22 (16-byte signature)
        Assert.Matches("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$", token);
    }

    [Fact]
    public void Token_IsDeterministic()
    {
        var service = CreateService();

        Assert.Equal(service.CreateToken(TicketId, EventId), service.CreateToken(TicketId, EventId));
    }

    [Fact]
    public void Token_SignedWithAnotherKey_IsRejected()
    {
        var foreign = CreateService("another-ticket-signing-key-0123456789ab").CreateToken(TicketId, EventId);

        Assert.False(CreateService().TryValidate(foreign, out var claims));
        Assert.Equal(default, claims);
    }

    [Fact]
    public void Token_WithSwappedPayload_IsRejected()
    {
        // Attacker re-uses a genuine signature with the ids of a ticket they do not own.
        var service = CreateService();
        var genuine = service.CreateToken(TicketId, EventId);
        var forgedPayload = service.CreateToken(Guid.CreateVersion7(), EventId).Split('.')[0];

        Assert.False(service.TryValidate($"{forgedPayload}.{genuine.Split('.')[1]}", out _));
    }

    [Fact]
    public void Token_WithAnyFlippedPayloadBit_IsRejected()
    {
        var service = CreateService();
        var parts = service.CreateToken(TicketId, EventId).Split('.');
        var payload = Base64Url.DecodeFromChars(parts[0]);

        for (var i = 0; i < payload.Length * 8; i++)
        {
            var tampered = (byte[])payload.Clone();
            tampered[i / 8] ^= (byte)(1 << (i % 8));

            Assert.False(service.TryValidate($"{Base64Url.EncodeToString(tampered)}.{parts[1]}", out _), $"bit {i}");
        }
    }

    [Fact]
    public void Token_WithTamperedSignature_IsRejected()
    {
        var service = CreateService();
        var token = service.CreateToken(TicketId, EventId);
        var last = token[^1] == 'A' ? 'B' : 'A';

        Assert.False(service.TryValidate(token[..^1] + last, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("no-separator")]
    [InlineData("AAAA.AAAA")]
    [InlineData("a.b.c")]
    [InlineData("!!!not-base64!!!.@@@")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2ln")] // a JWT is not a ticket
    public void MalformedToken_IsRejectedWithoutThrowing(string? token)
    {
        Assert.False(CreateService().TryValidate(token, out _));
    }

    [Fact]
    public void TokenWithExtraBytes_IsRejected()
    {
        var service = CreateService();
        var parts = service.CreateToken(TicketId, EventId).Split('.');
        var longer = Base64Url.EncodeToString([.. Base64Url.DecodeFromChars(parts[0]), 0]);

        Assert.False(service.TryValidate($"{longer}.{parts[1]}", out _));
    }

    [Fact]
    public void HugeInput_IsRejected()
    {
        Assert.False(CreateService().TryValidate(new string('A', 10_000) + ".AAAA", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("too-short-key")]
    public void Options_WithMissingOrWeakKey_FailValidation(string key)
    {
        var validator = new DataAnnotationValidateOptions<TicketTokenOptions>(null);

        Assert.True(validator.Validate(null, new TicketTokenOptions { SigningKey = key }).Failed);
    }
}
