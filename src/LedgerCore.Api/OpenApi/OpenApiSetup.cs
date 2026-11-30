using LedgerCore.Api.Idempotency;
using LedgerCore.Domain.Accounts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;

namespace LedgerCore.Api.OpenApi;

internal static class OpenApiSetup
{
    public static IServiceCollection AddLedgerOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(options =>
        {
            // .NET 11 defaults to 3.2, which client generators don't read yet
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;

            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "ledger-core API";
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[BearerScheme] = Bearer;
                return Task.CompletedTask;
            });

            // 3.1 lets a bearer requirement name what it needs, so the policy goes there
            options.AddOperationTransformer((operation, context, _) =>
            {
                var policies = context.Description.ActionDescriptor.EndpointMetadata
                    .OfType<IAuthorizeData>()
                    .Select(data => data.Policy)
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (policies.Count > 0)
                {
                    operation.Security ??= [];
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference(BearerScheme, context.Document)] = policies,
                    });
                }

                return Task.CompletedTask;
            });

            // AccountId binds through TryParse, so the generator only sees a string
            options.AddOperationTransformer((operation, context, _) =>
            {
                var accountIds = context.Description.ParameterDescriptions
                    .Where(p => p.Type == typeof(AccountId))
                    .Select(p => p.Name)
                    .ToHashSet(StringComparer.Ordinal);

                var schemas = (operation.Parameters ?? [])
                    .Where(p => accountIds.Contains(p.Name!))
                    .Select(p => p.Schema)
                    .OfType<OpenApiSchema>();

                foreach (var schema in schemas)
                {
                    schema.Format = "uuid";
                }

                return Task.CompletedTask;
            });

            // the header is read by IdempotencyFilter, so no endpoint declares it
            options.AddOperationTransformer((operation, context, _) =>
            {
                if (HttpMethods.IsPost(context.Description.HttpMethod ?? string.Empty))
                {
                    operation.Parameters ??= [];
                    operation.Parameters.Add(IdempotencyKey);
                }

                return Task.CompletedTask;
            });
        });

    private const string BearerScheme = "Bearer";

    private static readonly OpenApiSecurityScheme Bearer = new()
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "An access token from the identity provider. Services ask for the ledger.read or ledger.write scope; "
            + "people get the ledger-viewer or ledger-operator role.",
    };

    private static readonly OpenApiParameter IdempotencyKey = new()
    {
        Name = IdempotencyFilter.KeyHeader,
        In = ParameterLocation.Header,
        Required = false,
        Description = "Send the same key to retry safely: a repeat gets the first response back. "
            + "The same key for a different request is a 422, and one still running is a 409.",
        Schema = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = IdempotencyFilter.MaxKeyLength },
    };
}
