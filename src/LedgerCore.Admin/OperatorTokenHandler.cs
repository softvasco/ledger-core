using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;

namespace LedgerCore.Admin;

/// <summary>Sends the signed-in operator's access token with each call to the ledger API.</summary>
public sealed class OperatorTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    public const string AccessToken = "access_token";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // pages render statically, so a request is always there; an interactive component would have none
        var context = accessor.HttpContext
            ?? throw new InvalidOperationException("The back office can only call the API while it renders a request.");

        if (await context.GetTokenAsync(AccessToken) is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
