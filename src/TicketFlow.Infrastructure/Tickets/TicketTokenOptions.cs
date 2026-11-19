using System.ComponentModel.DataAnnotations;

namespace TicketFlow.Infrastructure.Tickets;

public sealed class TicketTokenOptions
{
    public const string SectionName = "Tickets";

    /// <summary>HMAC-SHA256 secret. Separate from the JWT key: leaking or rotating one must not affect the other.</summary>
    [Required, MinLength(32)] public string SigningKey { get; set; } = string.Empty;
}
