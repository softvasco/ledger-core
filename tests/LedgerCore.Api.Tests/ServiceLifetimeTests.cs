using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerCore.Api.Tests;

public class ServiceLifetimeTests
{
    // ValidateOnBuild can't see inside factories, so a captive scoped service only shows on resolve
    [Fact]
    public void Every_registered_service_resolves_from_a_request_scope_with_scope_checks_on()
    {
        IServiceCollection? registered = null;
        using var api = new LedgerApi().WithWebHostBuilder(host =>
        {
            host.UseDefaultServiceProvider(options =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            });
            host.ConfigureTestServices(services => registered = services);
        });

        using var scope = api.Services.CreateScope();

        var failures = registered!
            .Where(descriptor => !descriptor.IsKeyedService && !descriptor.ServiceType.ContainsGenericParameters)
            .Select(descriptor => descriptor.ServiceType)
            .Distinct()
            .Select(type => Resolve(scope.ServiceProvider, type))
            .OfType<string>()
            .ToList();

        Assert.Empty(failures);
    }

    private static string? Resolve(IServiceProvider services, Type type)
    {
        try
        {
            _ = services.GetServices(type).ToList();
            return null;
        }
        catch (InvalidOperationException error)
        {
            return $"{type.FullName}: {error.Message}";
        }
    }
}
