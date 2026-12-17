using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TicketFlow.Api.Auth;
using TicketFlow.Api.Common;
using TicketFlow.Api.Realtime;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Domain.Users;
using TicketFlow.Infrastructure;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Api;

internal static class ApiServiceCollectionExtensions
{
    public const string CorsPolicy = "web";

    public static IServiceCollection AddApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<IClientContext, ClientContext>();
        services.AddSingleton<ITokenService, JwtTokenService>();

        services.AddProblemDetails(options => options.CustomizeProblemDetails = ctx =>
            ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
        services.AddExceptionHandler<GlobalExceptionHandler>();

        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddOpenApi();
        services.AddApiRateLimiting(configuration);

        services.AddCors(options => options.AddPolicy(CorsPolicy, policy => policy
            .WithOrigins(configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));

        services.AddJwtAuthentication(configuration);
        services.AddTicketTokens(configuration);
        services.AddPaymentWebhooks(configuration);

        // Behind nginx / an ingress the TCP peer is the proxy. Without this, RemoteIpAddress is the proxy's IP
        // and per-IP rate limiting would throttle all users together. Forwarded headers from any upstream are
        // trusted, so the API port must only be reachable through the proxy: an internal Service in Kubernetes,
        // 127.0.0.1 in docker compose. Exposed directly, a client could fake its IP and dodge the rate limits.
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            // How many proxies stand in front of the API (one: nginx / the ingress). Behind more (Azure Container Apps
            // ingress in front of nginx in front of the API's own ingress) every user would share one "IP" for the
            // rate limits - set it to the real hop count there. Never higher: extra hops would trust values the
            // client wrote itself into X-Forwarded-For.
            options.ForwardLimit = configuration.GetValue("ForwardedHeaders:ForwardLimit", 1);
        });

        services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddSingleton<IUserIdProvider, SubjectUserIdProvider>();

        if (configuration.GetValue($"{RabbitMqOptions.SectionName}:Enabled", defaultValue: true))
        {
            services.AddHostedService<RealtimeNotificationsConsumer>();
        }

        return services;
    }

    private static void AddJwtAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtOptions>, SigningKeysValidator>();
        services.AddOptions<RefreshTokenOptions>()
            .Bind(configuration.GetSection(RefreshTokenOptions.SectionName))
            .Validate(o => o.Lifetime > TimeSpan.Zero && o.MaxSessionAge >= o.Lifetime,
                "RefreshTokens:Lifetime must be positive and RefreshTokens:MaxSessionAge must not be shorter.")
            .ValidateOnStart();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((options, jwt) =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Value.Issuer,
                    ValidAudience = jwt.Value.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Value.SigningKey)),
                    NameClaimType = AuthConstants.SubjectClaim,
                    RoleClaimType = AuthConstants.RoleClaim,
                    ClockSkew = TimeSpan.FromSeconds(30),
                };

                // Browsers cannot set headers on WebSocket requests, so SignalR sends the token in the query string.
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var token = context.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        {
                            context.Token = token;
                        }

                        return Task.CompletedTask;
                    },
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthConstants.AdminPolicy, policy => policy.RequireRole(nameof(UserRole.Admin)))
            .AddPolicy(AuthConstants.StaffPolicy, policy => policy.RequireRole(nameof(UserRole.Staff), nameof(UserRole.Admin)));
    }
}
