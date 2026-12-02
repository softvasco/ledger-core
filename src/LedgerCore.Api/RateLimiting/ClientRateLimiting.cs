using System.Globalization;
using System.Threading.RateLimiting;
using LedgerCore.Api.Problems;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace LedgerCore.Api.RateLimiting;

/// <summary>A fixed window per client, so one busy caller can't starve the rest.</summary>
public static class ClientRateLimiting
{
    public const string PolicyName = "per-client";
    public const string RateLimitedCode = "rate_limited";

    private const string UnknownClient = "unknown";
    private const string SubjectClaim = "sub";

    public static IServiceCollection AddClientRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<ClientRateLimitOptions>()
            .BindConfiguration(ClientRateLimitOptions.SectionName)
            .Validate(limits => limits.PermitLimit > 0 && limits.Window > TimeSpan.Zero, "RateLimiting needs a positive PermitLimit and Window.")
            .ValidateOnStart();

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteProblemAsync;
            options.AddPolicy(PolicyName, context =>
            {
                var limits = context.RequestServices.GetRequiredService<IOptions<ClientRateLimitOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(ClientOf(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limits.PermitLimit,
                    Window = limits.Window,
                    QueueLimit = 0,
                });
            });
        });
    }

    public static TBuilder WithClientRateLimit<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireRateLimiting(PolicyName)
            .WithMetadata(new ProducesResponseTypeMetadata(
                StatusCodes.Status429TooManyRequests, typeof(ProblemDetails), ["application/problem+json"]));

    // the token's subject, so callers behind one proxy or NAT don't share a window;
    // anonymous requests fall back to the address, which behind a proxy needs forwarded headers
    private static string ClientOf(HttpContext context) =>
        context.User.FindFirst(SubjectClaim)?.Value is { Length: > 0 } subject
            ? $"caller:{subject}"
            : $"address:{context.Connection.RemoteIpAddress?.ToString() ?? UnknownClient}";

    private static async ValueTask WriteProblemAsync(OnRejectedContext rejected, CancellationToken cancellationToken)
    {
        var http = rejected.HttpContext;
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Detail = "Too many requests from this client. Try again after the number of seconds in Retry-After.",
                Extensions = { [DomainProblems.CodeExtension] = RateLimitedCode },
            },
        });
    }
}

public sealed class ClientRateLimitOptions
{
    public const string SectionName = "RateLimiting";

    public int PermitLimit { get; set; } = 600;
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}
