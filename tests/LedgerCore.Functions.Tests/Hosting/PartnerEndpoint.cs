using System.Collections.Concurrent;
using LedgerCore.Functions.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerCore.Functions.Tests.Hosting;

/// <summary>A real HTTP endpoint the function can reach from its container. Answers 200 unless told otherwise for an id.</summary>
public sealed class PartnerEndpoint : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, int> _answers = new();
    private readonly ConcurrentQueue<Delivery> _calls = new();

    public PartnerEndpoint()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://0.0.0.0:0");
        _app = builder.Build();
        _app.MapPost("/hooks", Receive);
    }

    public ushort Port { get; private set; }

    public async Task StartAsync()
    {
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Port = (ushort)new Uri(address.Replace("0.0.0.0", "localhost", StringComparison.Ordinal)).Port;
    }

    public void Answer(string id, int status) => _answers[id] = status;

    public Delivery[] CallsFor(string id) => [.. _calls.Where(c => c.Id == id)];

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task<IResult> Receive(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        var call = new Delivery(
            request.Headers[WebhookSender.IdHeader].ToString(),
            request.Headers[WebhookSender.TimestampHeader].ToString(),
            request.Headers[WebhookSender.SignatureHeader].ToString(),
            await reader.ReadToEndAsync(request.HttpContext.RequestAborted));
        _calls.Enqueue(call);
        return Results.StatusCode(_answers.GetValueOrDefault(call.Id, StatusCodes.Status200OK));
    }

    public sealed record Delivery(string Id, string Timestamp, string Signature, string Body);
}
