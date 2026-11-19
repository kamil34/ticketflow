namespace TicketFlow.Api.Auth;

internal static class AuthConstants
{
    public const string RoleClaim = "role";
    public const string SubjectClaim = "sub";
    public const string AdminPolicy = "Admin";
    /// <summary>Gate check-in: venue staff and admins.</summary>
    public const string StaffPolicy = "Staff";
}
