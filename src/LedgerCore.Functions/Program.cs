using LedgerCore.Functions.Webhooks;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Hosting;

var builder = FunctionsApplication.CreateBuilder(args);
builder.Services.AddWebhooks(builder.Configuration);
await builder.Build().RunAsync().ConfigureAwait(false);
