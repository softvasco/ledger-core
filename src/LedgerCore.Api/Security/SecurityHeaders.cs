namespace LedgerCore.Api.Security;

/// <summary>Headers that stop a browser from sniffing or embedding API responses.</summary>
public static class SecurityHeaders
{
    public const string ContentTypeOptions = "X-Content-Type-Options";
    public const string ResourcePolicy = "Cross-Origin-Resource-Policy";
    public const string NoSniff = "nosniff";
    public const string SameOrigin = "same-origin";

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            // set on starting so problem responses written further down get them as well
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[ContentTypeOptions] = NoSniff;
                context.Response.Headers[ResourcePolicy] = SameOrigin;
                return Task.CompletedTask;
            });
            return next(context);
        });
}
