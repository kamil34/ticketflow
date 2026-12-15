using TicketFlow.Api.Common;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Api.Auth;

/// <summary>
/// The refresh token lives only in an httpOnly cookie (unreadable for JavaScript, so an XSS cannot exfiltrate it),
/// scoped to /api/auth (never sent with ordinary API calls) and SameSite=Strict (never sent on cross-site requests).
/// </summary>
internal static class RefreshTokenCookie
{
    public const string Name = "ticketflow_refresh";
    public const string Path = "/api/auth";

    public static string? ReadRefreshToken(this HttpContext http) => http.Request.Cookies[Name];

    /// <summary>Returns the response body and, if a new refresh token was issued, sets it as the cookie.</summary>
    public static IResult SignIn(this HttpContext http, AuthSession session)
    {
        if (session.RefreshToken is { } refreshToken)
        {
            http.Response.Cookies.Append(Name, refreshToken.Token, CreateOptions(http, refreshToken.ExpiresAt));
        }

        http.Response.Headers.CacheControl = "no-store"; // the body carries an access token
        return TypedResults.Ok(session.Response);
    }

    public static void DeleteRefreshToken(this HttpContext http) => http.Response.Cookies.Delete(Name, CreateOptions(http, expires: null));

    /// <summary>
    /// Always Secure over https. Over plain http only in Development (Chrome/Firefox accept Secure cookies on
    /// http://localhost, but Safari and LAN addresses like http://192.168.x.x do not) or when explicitly allowed for a
    /// TLS-less demo cluster. Behind an ingress TLS usually ends at the proxy, so production never relies on IsHttps.
    /// </summary>
    private static bool IsSecure(HttpContext http)
    {
        if (http.Request.IsHttps)
        {
            return true;
        }

        var services = http.RequestServices;
        var insecureAllowed = services.GetRequiredService<IHostEnvironment>().IsDevelopment()
            || services.GetRequiredService<IConfiguration>().GetValue<bool>("RefreshTokens:AllowInsecureCookie");
        return !insecureAllowed;
    }

    private static CookieOptions CreateOptions(HttpContext http, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = IsSecure(http),
        SameSite = SameSiteMode.Strict,
        Path = Path,
        Expires = expires,
        IsEssential = true,
    };
}

/// <summary>
/// Defence in depth against CSRF on the cookie-authenticated endpoints: a cross-origin page can only send a custom
/// header after a CORS preflight, which our policy only grants to the configured origins. Plain HTML forms and
/// "simple" fetches cannot add it at all.
/// </summary>
internal sealed class RequireCsrfHeaderFilter : IEndpointFilter
{
    public const string HeaderName = "X-Requested-With";

    private static readonly Error MissingHeader =
        Error.Forbidden("Auth.CsrfHeaderMissing", $"The '{HeaderName}' header is required for this endpoint.");

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        string.IsNullOrWhiteSpace(context.HttpContext.Request.Headers[HeaderName])
            ? ValueTask.FromResult<object?>(MissingHeader.ToProblem())
            : next(context);
}

internal sealed class ClientContext(IHttpContextAccessor accessor) : IClientContext
{
    // ForwardedHeaders middleware has already replaced the proxy address with the real client IP.
    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public string? UserAgent => accessor.HttpContext?.Request.Headers.UserAgent.ToString();
}
