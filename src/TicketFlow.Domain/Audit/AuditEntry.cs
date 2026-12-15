using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Audit;

/// <summary>
/// Who did what, when and from where. Written in the same transaction as the change itself and never changed
/// afterwards (a database trigger refuses updates and deletes).
/// </summary>
public sealed class AuditEntry : Entity
{
    public const int ActionMaxLength = 64;
    public const int DetailsMaxLength = 1000;
    public const int IpAddressMaxLength = 45; // IPv6 text form

    /// <summary>After this the IP address is cleared. The database refuses it earlier (migration AuditIpRetention).</summary>
    public static readonly TimeSpan IpRetention = TimeSpan.FromDays(90);

    private AuditEntry(Guid id, Guid actorId, string action, Guid? subjectId, string details, string? ipAddress, DateTimeOffset occurredAt)
        : base(id)
    {
        ActorId = actorId;
        Action = action;
        SubjectId = subjectId;
        Details = details;
        IpAddress = ipAddress;
        OccurredAt = occurredAt;
    }

    private AuditEntry() { }

    /// <summary>No foreign key on purpose: the history outlives the account.</summary>
    public Guid ActorId { get; private set; }
    public string Action { get; private set; } = null!;
    public Guid? SubjectId { get; private set; }
    public string Details { get; private set; } = null!;
    public string? IpAddress { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Never fails: a too long text is cut instead of blocking the change being recorded.</summary>
    public static AuditEntry Record(
        Guid actorId, string action, Guid? subjectId, string details, string? ipAddress, DateTimeOffset now) =>
        new(Guid.CreateVersion7(now), actorId, action, subjectId, Cut(details, DetailsMaxLength),
            ipAddress is null ? null : Cut(ipAddress, IpAddressMaxLength), now);

    private static string Cut(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        // Don't leave half of a surrogate pair at the end: PostgreSQL refuses invalid UTF-8.
        var end = char.IsHighSurrogate(text[maxLength - 2]) ? maxLength - 2 : maxLength - 1;
        return text[..end] + "…";
    }
}

/// <summary>Stored values - rename only together with a data migration.</summary>
public static class AuditActions
{
    public const string EventCreated = "event.created";
    public const string EventUpdated = "event.updated";
    public const string EventCancelled = "event.cancelled";
    public const string SignedIn = "session.signed_in";
    public const string PasswordChanged = "password.changed";
    public const string PasswordReset = "password.reset";
}
