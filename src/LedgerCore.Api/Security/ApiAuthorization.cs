using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LedgerCore.Api.Security;

/// <summary>Bearer tokens checked for scopes (services) or roles (people).</summary>
public static class ApiAuthorization
{
    public const string ReadPolicy = "ledger.read";
    public const string WritePolicy = "ledger.write";
    public const string OperatorPolicy = "ledger.operate";

    public const string ReadScope = "ledger.read";
    public const string WriteScope = "ledger.write";
    public const string ViewerRole = "ledger-viewer";
    public const string OperatorRole = "ledger-operator";

    public const string ScopeClaim = "scope";
    public const string RolesClaim = "roles";

    public static IServiceCollection AddApiAuthorization(this IServiceCollection services)
    {
        services.AddOptions<ApiAuthOptions>()
            .BindConfiguration(ApiAuthOptions.SectionName)
            .Validate(auth => auth.IsValid, $"{ApiAuthOptions.SectionName} needs an absolute Authority and an Audience.")
            .ValidateOnStart();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<ApiAuthOptions>>((jwt, auth) =>
            {
                jwt.Authority = auth.Value.Authority;
                jwt.Audience = auth.Value.Audience;
                jwt.RequireHttpsMetadata = auth.Value.RequireHttpsMetadata;

                // keep the provider's claim names, so "scope" and "roles" arrive as they were issued
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.NameClaimType = "preferred_username";
                jwt.TokenValidationParameters.RoleClaimType = RolesClaim;
            });

        // a write scope or the operator role can read too, so a write endpoint never needs both
        services.AddAuthorizationBuilder()
            .AddPolicy(ReadPolicy, policy => policy.RequireAssertion(context =>
                HasScope(context.User, ReadScope) || HasScope(context.User, WriteScope)
                || context.User.IsInRole(ViewerRole) || context.User.IsInRole(OperatorRole)))
            .AddPolicy(WritePolicy, policy => policy.RequireAssertion(context =>
                HasScope(context.User, WriteScope) || context.User.IsInRole(OperatorRole)))
            .AddPolicy(OperatorPolicy, policy => policy.RequireRole(OperatorRole));

        return services;
    }

    public static TBuilder RequireRead<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(ReadPolicy)
            .WithMetadata(Problem(StatusCodes.Status401Unauthorized), Problem(StatusCodes.Status403Forbidden));

    public static TBuilder RequireWrite<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(WritePolicy);

    // rebuilding read models is a job for a person on call, so no service scope grants it
    public static TBuilder RequireOperator<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(OperatorPolicy)
            .WithMetadata(Problem(StatusCodes.Status401Unauthorized), Problem(StatusCodes.Status403Forbidden));

    private static ProducesResponseTypeMetadata Problem(int status) =>
        new(status, typeof(ProblemDetails), ["application/problem+json"]);

    // OAuth sends the granted scopes as one space-separated claim
    private static bool HasScope(ClaimsPrincipal user, string scope) =>
        user.FindAll(ScopeClaim).Any(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope));
}

public sealed class ApiAuthOptions
{
    public const string SectionName = "Auth";

    public string Authority { get; set; } = "";
    public string Audience { get; set; } = "";
    public bool RequireHttpsMetadata { get; set; } = true;

    public bool IsValid => Uri.TryCreate(Authority, UriKind.Absolute, out _) && !string.IsNullOrWhiteSpace(Audience);
}
