using LedgerCore.Api.Accounts;
using LedgerCore.Api.Messaging;
using LedgerCore.Api.OpenApi;
using LedgerCore.Api.Projections;
using LedgerCore.Api.Problems;
using LedgerCore.Api.RateLimiting;
using LedgerCore.Api.Security;
using LedgerCore.Api.Settings;
using LedgerCore.Api.Storage;
using LedgerCore.Api.Transfers;
using LedgerCore.Application.Accounts;
using LedgerCore.Application.Commands;
using LedgerCore.Application.Diagnostics;
using LedgerCore.Application.Idempotency;
using LedgerCore.Application.Projections;
using LedgerCore.Application.Queries;
using LedgerCore.Application.Snapshots;
using LedgerCore.Application.Transfers;
using LedgerCore.Infrastructure.Projections;
using LedgerCore.ServiceDefaults;
using OutboxKit;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddLedgerAppConfiguration();
builder.AddLedgerKeyVault();

builder.AddServiceDefaults(LedgerTelemetry.SourceName, OutboxMetrics.MeterName);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ProblemExceptionHandler>();
builder.Services.AddLedgerOpenApi();
builder.Services.AddClientRateLimiting();
builder.Services.AddApiAuthorization();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LedgerMetrics>();

builder.Services.AddLedgerStorage(builder.Configuration);
builder.Services.AddLedgerMessaging(builder.Configuration);
builder.Services.AddSingleton(new IdempotencyOptions());
builder.Services.AddSingleton(new SnapshotPolicy(100));

// for read models in memory; the SQL Server one keeps its checkpoint in its own tables
builder.Services.AddSingleton<ICheckpointStore, InMemoryCheckpointStore>();
builder.Services.AddSingleton<ProjectionRunner>();
builder.Services.AddHostedService<ProjectionCatchUp>();
builder.Services.AddSingleton<ProjectionRebuilds>();
builder.Services.AddScoped<AccountRepository>();
builder.Services.AddScoped<TransferRepository>();
builder.Services.AddScoped<TransferProcessManager>();
builder.Services.AddCommands(typeof(OpenAccount).Assembly);
builder.Services.AddQueries(typeof(GetAccount).Assembly);

var app = builder.Build();

app.UseSecurityHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();

// after authentication so the limit can key on the caller, before authorization so 401s count too
app.UseRateLimiter();
app.UseAuthorization();

app.MapOpenApi();
if (app.Environment.IsDevelopment())
{
    app.MapScalarApiReference();
}

app.MapDefaultEndpoints();
app.MapAccounts();
app.MapTransfers();
app.MapProjectionAdmin(app.Configuration);

app.Run();
