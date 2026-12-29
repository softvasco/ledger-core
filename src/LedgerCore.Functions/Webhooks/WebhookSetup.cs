using Microsoft.Extensions.Azure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LedgerCore.Functions.Webhooks;

internal static class WebhookSetup
{
    public static IServiceCollection AddWebhooks(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WebhookOptions>()
            .Bind(configuration.GetSection(WebhookOptions.Section))
            .ValidateDataAnnotations()
            .Validate(o => o.Url is { IsAbsoluteUri: true, Scheme: "https" or "http" }, "Webhooks:Url must be an absolute http or https address.")
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(provider => new WebhookSignature(provider.GetRequiredService<IOptions<WebhookOptions>>().Value.Secret));
        services.AddHttpClient<WebhookSender>((provider, http) =>
            {
                var options = provider.GetRequiredService<IOptions<WebhookOptions>>().Value;
                http.BaseAddress = options.Url;
                http.Timeout = options.Timeout;
            })
            // a redirect would send the payload somewhere nobody configured
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        // the section the trigger reads, so a connection string and a managed identity both work here too
        services.AddAzureClients(clients => clients.AddServiceBusClient(configuration.GetSection("ServiceBus")));
        services.AddTransient<DeadLetterReplay>();
        return services;
    }
}
