using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using TicketFlow.Api.Auth;

namespace TicketFlow.Api.Common;

internal static class RateLimitPolicies
{
    public const string Reservations = "reservations";
    public const string Auth = "auth";

    /// <summary>Cookie session endpoints (refresh, logout): far more frequent than logins, still not unlimited.</summary>
    public const string Session = "session";

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var reservationLimit = configuration.GetValue("RateLimiting:ReservationsPer10Seconds", 10);
        var authLimit = configuration.GetValue("RateLimiting:AuthPerMinute", 20);
        // Every full page load refreshes the session, and many users can share one IP (office, venue Wi-Fi).
        var sessionLimit = configuration.GetValue("RateLimiting:SessionPerMinute", 300);

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Per user: stops a single client from hammering seat holds (bots, double clicks).
            options.AddPolicy(Reservations, http => RateLimitPartition.GetFixedWindowLimiter(
                http.User.FindFirst(AuthConstants.SubjectClaim)?.Value ?? http.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = reservationLimit, Window = TimeSpan.FromSeconds(10) }));

            // Per IP: slows down credential stuffing.
            options.AddPolicy(Auth, http => RateLimitPartition.GetSlidingWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new SlidingWindowRateLimiterOptions { PermitLimit = authLimit, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 4 }));

            // Per IP: generous on purpose (see sessionLimit) - it only stops floods.
            options.AddPolicy(Session, http => RateLimitPartition.GetSlidingWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new SlidingWindowRateLimiterOptions { PermitLimit = sessionLimit, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 4 }));
        });
    }
}
