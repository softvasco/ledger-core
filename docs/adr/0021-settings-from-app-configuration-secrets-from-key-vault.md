# 21. Settings from App Configuration, secrets from Key Vault

Date: 2026-12-14

## Status

Accepted

## Context

The API reads everything from appsettings, environment variables and user secrets. That's fine for one instance, but once there are a few (the API, the dispatcher, later a Functions worker), changing a rate limit means a redeploy of each, and the database password sits in an environment variable on every host.

Azure has a service for each half: App Configuration for settings that change without a deploy, and Key Vault for secrets. Both have Aspire client integrations. Only App Configuration has an emulator from Microsoft. For Key Vault there's a community emulator, but the client has to turn off its challenge and resource checks to talk to it, which isn't something I want to test against and then ship.

There's no Azure subscription behind this repo, so whatever I pick has to run fully locally and in CI.

## Decision

- Both are optional and switched on by a connection string, like the database and Service Bus. `ConnectionStrings:AppConfig` loads settings, `ConnectionStrings:KeyVault` (the vault URI) loads secrets. Without them the API runs on its own files, which is how tests and `dotnet run` work.
- Only keys under `Ledger:` in App Configuration and secrets named `Ledger--...` in Key Vault are loaded, with the prefix trimmed. One store or vault can then serve more than one app, and a typo in another team's key can't change ours.
- Order is appsettings, environment, App Configuration, Key Vault. The last one wins, so a secret can't be shadowed by a stale setting.
- Disabled secrets are skipped. Rotating a password means adding a new version and disabling the old one, and the API should never start on the old one.
- If a store is configured but unreachable, the API fails to start. Running on defaults would hide a broken deployment behind a working health check.
- Locally the AppHost runs the App Configuration emulator. It doesn't add Key Vault: user secrets and environment variables are the local fallback for secrets. The prefix filter is unit tested on its own, and the App Configuration path is tested against the emulator.

## Consequences

- Settings and secrets change without a code change, but App Configuration and Key Vault are read once at start-up. A new value needs a restart. Refresh with a sentinel key can come later if something needs it.
- The Key Vault path is only exercised by unit tests until there's a real vault. The code around it is the Aspire integration plus about twenty lines of ours, so I'm fine with that for now.
- In Azure both use the app's managed identity through `DefaultAzureCredential`, so no secret is needed to reach the secrets.
