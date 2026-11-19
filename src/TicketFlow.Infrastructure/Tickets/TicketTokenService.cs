using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;

namespace TicketFlow.Infrastructure.Tickets;

/// <summary>
/// Compact signed ticket token: <c>base64url(version | ticketId | eventId) "." base64url(HMAC-SHA256(key, payload)[..16])</c>.
/// 67 ASCII characters - small enough for a low-density QR code that phone cameras read instantly, even from
/// a cracked screen. A JWT carrying the same data would be several times longer (header, JSON claims, full signature).
/// The token is not encrypted (ids are not secret); it is only unforgeable without the server key.
/// </summary>
internal sealed class TicketTokenService : ITicketTokenService
{
    private const byte CurrentVersion = 1;
    private const int GuidSize = 16;
    private const int PayloadSize = 1 + GuidSize + GuidSize;
    private const int SignatureSize = 16; // 128-bit truncated HMAC (RFC 2104 allows truncation to >= half the hash length)
    private const int MaxTokenLength = 128; // cheap guard before any decoding work

    private readonly byte[] _key;

    public TicketTokenService(IOptions<TicketTokenOptions> options) =>
        _key = Encoding.UTF8.GetBytes(options.Value.SigningKey);

    public string CreateToken(Guid ticketId, Guid eventId)
    {
        Span<byte> payload = stackalloc byte[PayloadSize];
        payload[0] = CurrentVersion;
        ticketId.TryWriteBytes(payload.Slice(1, GuidSize), bigEndian: true, out _);
        eventId.TryWriteBytes(payload.Slice(1 + GuidSize, GuidSize), bigEndian: true, out _);

        Span<byte> signature = stackalloc byte[SignatureSize];
        Sign(payload, signature);

        return $"{Base64Url.EncodeToString(payload)}.{Base64Url.EncodeToString(signature)}";
    }

    public bool TryValidate(string? token, out TicketTokenClaims claims)
    {
        claims = default;
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
        {
            return false;
        }

        var separator = token.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator != token.LastIndexOf('.'))
        {
            return false;
        }

        // One spare byte in each buffer: over-long input fails instead of being silently truncated.
        Span<byte> payloadBuffer = stackalloc byte[PayloadSize + 1];
        Span<byte> signatureBuffer = stackalloc byte[SignatureSize + 1];
        if (!TryDecode(token.AsSpan(0, separator), payloadBuffer, PayloadSize) ||
            !TryDecode(token.AsSpan(separator + 1), signatureBuffer, SignatureSize))
        {
            return false;
        }

        var payload = payloadBuffer[..PayloadSize];
        Span<byte> expected = stackalloc byte[SignatureSize];
        Sign(payload, expected);

        // Constant-time: response timing must not reveal how many leading signature bytes were right.
        if (!CryptographicOperations.FixedTimeEquals(expected, signatureBuffer[..SignatureSize]) || payload[0] != CurrentVersion)
        {
            return false;
        }

        claims = new TicketTokenClaims(
            new Guid(payload.Slice(1, GuidSize), bigEndian: true),
            new Guid(payload.Slice(1 + GuidSize, GuidSize), bigEndian: true));
        return true;
    }

    private void Sign(ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(_key, payload, mac);
        mac[..destination.Length].CopyTo(destination);
    }

    // The OperationStatus overload never throws (TryDecodeFromChars throws FormatException on invalid characters),
    // so garbage scanned from a random QR code is just "invalid", not a 500.
    private static bool TryDecode(ReadOnlySpan<char> source, Span<byte> destination, int expectedLength) =>
        Base64Url.DecodeFromChars(source, destination, out _, out var written) == OperationStatus.Done && written == expectedLength;
}
