# Deploying to Azure

`deploy/azure` has Bicep for Azure Container Apps: the API, the back office and the webhook function, with Service Bus, Azure SQL, a registry, a vault and Application Insights around them. Why it looks like this is in [ADR 25](adr/0025-container-apps-from-bicep.md).

I don't have an Azure subscription behind this repo, so none of this has been deployed. CI builds and lints the templates, and I ran the API against a SQL Server user with only the three roles below. Treat the first real deployment as a test, and start with `az deployment group what-if`.

It takes two deployments, because the apps can't start until their images, secrets and database user exist.

**1. The platform**

```bash
az group create -n ledger -l westeurope
az deployment group create -g ledger -n platform -f deploy/azure/platform.bicep \
  -p sqlAdminLogin=dba@example.com sqlAdminObjectId=<object id>
```

The outputs have the names of the registry, the vault and the SQL server.

**2. Images, secrets and the database user**

```bash
for app in api admin functions; do
  az acr import -n <registry> --source ghcr.io/softvasco/ledger-core-$app:<version> --image ledger-core-$app:<version>
done

az keyvault secret set --vault-name <vault> -n webhook-secret --value "whsec_$(openssl rand -base64 32)"
az keyvault secret set --vault-name <vault> -n admin-oidc-client-secret --value <from your provider>
```

Setting secrets needs the Key Vault Secrets Officer role, even for the owner of the subscription. Use a version after 0.10.0: earlier ones can't sign in to SQL or Service Bus with an identity.

Then, on the `ledger` database, signed in as the administrator from step 1:

```sql
create user [ledger-api] from external provider;
alter role db_datareader add member [ledger-api];
alter role db_datawriter add member [ledger-api];
alter role db_ddladmin add member [ledger-api]; -- the API creates its tables on start
```

**3. The apps**

```bash
az deployment group create -g ledger -n apps -f deploy/azure/apps.bicep \
  -p version=<version> authority=https://id.example.com/realms/ledger webhookUrl=https://partner.example.com/hooks
```

A new release is step 3 again with another version, after importing its images. Add the back office's `/signin-oidc` address to the provider's redirect list.
