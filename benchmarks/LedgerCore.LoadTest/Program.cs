using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using LedgerCore.LoadTest;

// run with RateLimiting__PermitLimit raised: every client shares ledger-dev's 600 calls a minute
var options = LoadTestOptions.Parse(args);
using var http = new HttpClient { BaseAddress = options.Api };
using var token = new TokenSource(options.Authority);

Console.WriteLine($"{options.Transfers} transfers per client against {options.Api}, after {options.Warmup} warm-up transfers each");
Console.WriteLine(options.Shared ? "every client moves money between the same two accounts" : "each client has its own two accounts");
Console.WriteLine();
Console.WriteLine("| Clients | Transfers/s | p50 ms | p95 ms | p99 ms | Not 201 |");
Console.WriteLine("|---:|---:|---:|---:|---:|---|");

foreach (var clients in options.Clients)
{
    var shared = options.Shared ? await OpenPair() : default;
    var pairs = await Task.WhenAll(Enumerable.Range(0, clients).Select(async _ => options.Shared ? shared : await OpenPair()));
    var failures = new ConcurrentDictionary<HttpStatusCode, int>();

    await Task.WhenAll(pairs.Select(async pair =>
    {
        for (var i = 0; i < options.Warmup; i++)
        {
            await Transfer(pair, failures);
        }
    }));
    failures.Clear();

    var total = Stopwatch.StartNew();
    var latencies = await Task.WhenAll(pairs.Select(async pair =>
    {
        var own = new double[options.Transfers];
        for (var i = 0; i < options.Transfers; i++)
        {
            var start = Stopwatch.GetTimestamp();
            await Transfer(pair, failures);
            own[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        return own;
    }));
    total.Stop();

    var all = latencies.SelectMany(l => l).Order().ToArray();
    var notCreated = failures.IsEmpty ? "0" : string.Join(", ", failures.Select(f => $"{(int)f.Key}: {f.Value}"));
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"| {clients} | {all.Length / total.Elapsed.TotalSeconds:F0} | {Percentile(all, 0.50):F2} | {Percentile(all, 0.95):F2} | {Percentile(all, 0.99):F2} | {notCreated} |"));
}

async Task<(Guid Source, Guid Destination)> OpenPair()
{
    var source = await Open();
    var destination = await Open();
    using var deposit = await Send("accounts/" + source + "/deposits", new { amount = 1_000_000m, currency = "EUR" });
    deposit.EnsureSuccessStatusCode();
    return (source, destination);
}

async Task<Guid> Open()
{
    using var response = await Send("accounts", new { iban = "PT50 0002 0123 1234 5678 9015 4", currency = "EUR" });
    response.EnsureSuccessStatusCode();
    var body = await response.Content.ReadFromJsonAsync<JsonElement>();
    return body.GetProperty("id").GetGuid();
}

async Task Transfer((Guid Source, Guid Destination) pair, ConcurrentDictionary<HttpStatusCode, int> failures)
{
    using var response = await Send("transfers", new { source = pair.Source, destination = pair.Destination, amount = 0.01m, currency = "EUR" });
    await response.Content.ReadAsByteArrayAsync();
    if (response.StatusCode != HttpStatusCode.Created)
    {
        failures.AddOrUpdate(response.StatusCode, 1, (_, count) => count + 1);
    }
}

async Task<HttpResponseMessage> Send(string path, object body)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token.GetAsync());
    request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
    return await http.SendAsync(request);
}

static double Percentile(double[] sorted, double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];
