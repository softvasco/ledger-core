using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace LedgerCore.Admin;

/// <summary>Uses the refresh token when the saved access token is about to expire.</summary>
public sealed class AccessTokenRefresher(IOptionsMonitor<OpenIdConnectOptions> oidc, TimeProvider time)
{
    public const string RefreshToken = "refresh_token";
    public const string ExpiresAt = "expires_at";

    // refresh a little early, so the token can't run out between this check and the API call
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);

    public async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!ExpiresSoon(context.Properties))
        {
            return;
        }

        var refreshToken = context.Properties.GetTokenValue(RefreshToken);
        var tokens = refreshToken is null ? null : await RefreshAsync(refreshToken, context.HttpContext.RequestAborted);
        if (tokens is null)
        {
            // the provider said no: sign in again rather than call the API with a dead token
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        context.Properties.UpdateTokenValue(OperatorTokenHandler.AccessToken, tokens.AccessToken);
        if (tokens.RefreshToken is { } rotated)
        {
            context.Properties.UpdateTokenValue(RefreshToken, rotated);
        }

        var expires = time.GetUtcNow().AddSeconds(tokens.ExpiresIn);
        context.Properties.UpdateTokenValue(ExpiresAt, expires.ToString("o", CultureInfo.InvariantCulture));
        context.ShouldRenew = true;
    }

    private bool ExpiresSoon(AuthenticationProperties properties) =>
        properties.GetTokenValue(ExpiresAt) is { } value
        && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expires)
        && expires - Margin <= time.GetUtcNow();

    private async Task<TokenResponse?> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var options = oidc.Get(OpenIdConnectDefaults.AuthenticationScheme);
        var configuration = await options.ConfigurationManager!.GetConfigurationAsync(cancellationToken);

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = RefreshToken,
            ["refresh_token"] = refreshToken,
            ["client_id"] = options.ClientId!,
        };
        if (options.ClientSecret is { } secret)
        {
            form["client_secret"] = secret;
        }

        using var content = new FormUrlEncodedContent(form);
        using var response = await options.Backchannel.PostAsync(new Uri(configuration.TokenEndpoint), content, cancellationToken);

        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
            : null;
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
