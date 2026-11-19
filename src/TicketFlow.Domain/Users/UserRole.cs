namespace TicketFlow.Domain.Users;

/// <summary>Persisted as a string, so adding a value needs no migration (and never renumbers existing rows).</summary>
public enum UserRole
{
    Customer = 0,
    Admin = 1,
    /// <summary>Venue staff: may check tickets in at the gate, nothing else.</summary>
    Staff = 2,
}
