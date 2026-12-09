using System.Net.Http.Json;
using System.Text.Json;

namespace LedgerCore.LoadTest;

// one ledger-dev token for every client, fetched again a minute before it runs out
internal sealed class TokenSource(Uri authority) : IDisposable
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);

    private readonly HttpClient _http = new() { BaseAddress = authority };
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private string? _token;
    private DateTimeOffset _expiresAt;

    public async Task<string> GetAsync()
    {
        if (_token is { } current && DateTimeOffset.UtcNow < _expiresAt)
        {
            return current;
        }

        await _refresh.WaitAsync();
        try
        {
            if (_token is null || DateTimeOffset.UtcNow >= _expiresAt)
            {
                using var response = await _http.PostAsync(new Uri("protocol/openid-connect/token", UriKind.Relative), new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["grant_type"] = "client_credentials",
                        ["client_id"] = "ledger-dev",
                        ["client_secret"] = "ledger-dev",
                    }));
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                _token = body.GetProperty("access_token").GetString();
                _expiresAt = DateTimeOffset.UtcNow.AddSeconds(body.GetProperty("expires_in").GetInt32()) - Margin;
            }

            return _token!;
        }
        finally
        {
            _refresh.Release();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _refresh.Dispose();
    }
}
