using LedgerCore.AppHost;

var builder = DistributedApplication.CreateBuilder(args);
var keycloak = builder.AddIdentity();
var api = builder.AddLedger(keycloak);
builder.AddBackOffice(api, keycloak);
builder.Build().Run();
