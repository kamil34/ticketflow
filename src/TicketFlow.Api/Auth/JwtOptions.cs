using System.ComponentModel.DataAnnotations;

namespace TicketFlow.Api.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required] public string Issuer { get; set; } = "ticketflow";
    [Required] public string Audience { get; set; } = "ticketflow-web";
    [Required, MinLength(32)] public string SigningKey { get; set; } = string.Empty;
    /// <summary>Kept short: an access token cannot be revoked, the refresh token (cookie) keeps the session alive.</summary>
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);
}
