# Changelog

## [0.12.0](https://github.com/softvasco/ledger-core/compare/v0.11.0...v0.12.0) (2027-01-01)


### Features

* **projections:** run more than one API instance on SQL Server ([0f39e5f](https://github.com/softvasco/ledger-core/commit/0f39e5f6b23c37d76b5a44aa3081ecef320ac507))
* **projections:** skip a projection another instance is writing ([dfa8a4f](https://github.com/softvasco/ledger-core/commit/dfa8a4f92e0bc0e19366c5fdebf3fbe87c982062))
* **read-models:** lock the SQL Server read model per instance ([50e2212](https://github.com/softvasco/ledger-core/commit/50e2212bf649a1eeb8d5bed2d017c1a6697d2ecb))


### Bug Fixes

* **projections:** stop a slow writer moving the checkpoint back ([1d139b9](https://github.com/softvasco/ledger-core/commit/1d139b91da6f3cdf294970cfebaf0f888e9a9712))

## [0.11.0](https://github.com/softvasco/ledger-core/compare/v0.10.0...v0.11.0) (2026-12-31)


### Features

* **api:** accept a Service Bus namespace without a key ([f076a63](https://github.com/softvasco/ledger-core/commit/f076a63ca960bca8a1e0f252c41b7bd36b455e5d))
* **deploy:** Bicep for Azure Container Apps ([eaf3839](https://github.com/softvasco/ledger-core/commit/eaf3839a618e97ae5d1a86ff05604255c9333728))
* **deploy:** run on Azure Container Apps with managed identities ([2040bdc](https://github.com/softvasco/ledger-core/commit/2040bdc6f3c3307b9b4ed67ea57c0a8c1d74181b))


### Bug Fixes

* **storage:** bring back Entra sign-in for SQL Server ([516e8a6](https://github.com/softvasco/ledger-core/commit/516e8a6d3f489c8d751b51cd77bd33658bd7ae1b))

## [0.10.0](https://github.com/softvasco/ledger-core/compare/v0.9.0...v0.10.0) (2026-12-30)


### Features

* **functions:** publish a container image with each release ([cf99ac5](https://github.com/softvasco/ledger-core/commit/cf99ac51f2e34d7015ea07d477dfeaeb190e7ce4))
* **functions:** publish a container image with each release ([4b341d2](https://github.com/softvasco/ledger-core/commit/4b341d203714a6f5d8e82d9c2911c3a76368c8aa))

## [0.9.0](https://github.com/softvasco/ledger-core/compare/v0.8.0...v0.9.0) (2026-12-29)


### Features

* **functions:** replay dead-lettered webhooks on request ([c428474](https://github.com/softvasco/ledger-core/commit/c4284749829280f49bae4461ddb97f21eb7828dd))
* **functions:** replay dead-lettered webhooks on request ([80981b0](https://github.com/softvasco/ledger-core/commit/80981b05f4196f635d731de8dd86604680ecd5b5))
* **functions:** send webhooks for finished transfers ([c47f7e6](https://github.com/softvasco/ledger-core/commit/c47f7e6e65ba3378f3f5ad0fb016a3d2d0a3c471))
* **functions:** send webhooks for finished transfers ([9cdab81](https://github.com/softvasco/ledger-core/commit/9cdab81b8d480e575517bd4e83116b9b9af37fe1))
* **functions:** sign and post transfer events to a webhook ([9401600](https://github.com/softvasco/ledger-core/commit/9401600a8eae7c4d4be24713c71e7c5853968f51))

## [0.8.0](https://github.com/softvasco/ledger-core/compare/v0.7.0...v0.8.0) (2026-12-27)


### Features

* **messaging:** mark sent outbox messages ten at a time ([8972012](https://github.com/softvasco/ledger-core/commit/8972012c281055c0c95e539aedd5b78eece3c8bb))
* **messaging:** mark sent outbox messages ten at a time ([ad6981d](https://github.com/softvasco/ledger-core/commit/ad6981daf4837102ca7fdfdac721f11319db8911))

## [0.7.0](https://github.com/softvasco/ledger-core/compare/v0.6.0...v0.7.0) (2026-12-24)


### Features

* **messaging:** one trace from the request to the consumer ([5abbbd5](https://github.com/softvasco/ledger-core/commit/5abbbd524136de9888cfa1e33c3fc4ffa9221a87))
* outbox lag metrics and one trace through to the consumer ([f1fde23](https://github.com/softvasco/ledger-core/commit/f1fde23f476e72ecb1d60b09da994eef6e6a402e))
* **outbox:** export how far the relay is behind ([ad9cb8a](https://github.com/softvasco/ledger-core/commit/ad9cb8a38bb99608cd812031a4d9e4e9c4b0b2be))

## [0.6.0](https://github.com/softvasco/ledger-core/compare/v0.5.0...v0.6.0) (2026-12-23)


### Features

* **api:** consume the activity subscription and record each event once ([a498a1c](https://github.com/softvasco/ledger-core/commit/a498a1cb3d6af57338e4dba04642016ba54f2996))
* **api:** load shared settings from app configuration ([fd89919](https://github.com/softvasco/ledger-core/commit/fd89919cec2954df82f4e62dab31d7dcc080ef22))
* **api:** read ledger secrets from key vault when a vault is set ([ef64e36](https://github.com/softvasco/ledger-core/commit/ef64e36d0d2aad2d1455d422f2501b099310ca85))
* **api:** settings from app configuration, secrets from key vault ([4a5df71](https://github.com/softvasco/ledger-core/commit/4a5df718be59f1bb3939a642cae5f2c628c492af))
* **apphost:** run the app configuration emulator for the api ([366904d](https://github.com/softvasco/ledger-core/commit/366904d8600a8344ea847ed8bd47f44a5640f0fe))
* **event-store:** let an append carry messages for other services ([917431c](https://github.com/softvasco/ledger-core/commit/917431c2ff9b68263f7d853275d932432eb32ae3))
* **health:** report a stalled relay or an old outbox backlog ([144bb53](https://github.com/softvasco/ledger-core/commit/144bb5379ff99703d93687f55f233077d095ad39))
* **messaging:** account activity consumer with an inbox ([b6847f8](https://github.com/softvasco/ledger-core/commit/b6847f8e68625e6ae282da7642439b980194da86))
* **messaging:** clean up sent outbox rows and old inbox ids ([235361e](https://github.com/softvasco/ledger-core/commit/235361efa6a1ba739a9ffee7c12cdfe3ff027d66))
* **messaging:** dead-letter an unreadable message on its first delivery ([e286358](https://github.com/softvasco/ledger-core/commit/e286358ae5a0dc4b4c95e661a260dfe067105379))
* **messaging:** dead-letter poison messages in the activity consumer ([11b591f](https://github.com/softvasco/ledger-core/commit/11b591fb2b0aa1f317625e88ee32eaf8ea612ca0))
* **messaging:** delete sent outbox rows after a retention window ([7a7fb99](https://github.com/softvasco/ledger-core/commit/7a7fb9965c51f82f1666433982cc16d56fb62501))
* **messaging:** forget handled inbox ids after a retention window ([f48ae35](https://github.com/softvasco/ledger-core/commit/f48ae358fc715a408ef5d803f67f1ac2421b1e2d))
* **messaging:** record account activity once per message with an inbox ([569a022](https://github.com/softvasco/ledger-core/commit/569a0222131539e2a8b8738b17ee38c789765990))
* **messaging:** relay outbox messages to the events topic ([1cf2b7e](https://github.com/softvasco/ledger-core/commit/1cf2b7ee791f50896dee7daa4e7aae0bf67b7ada))
* **messaging:** turn ledger events into account activity lines ([e9790cd](https://github.com/softvasco/ledger-core/commit/e9790cda43a80c9b7bac7278dc062a2c7cf41e0a))
* **metrics:** count messages a consumer dead-letters ([2662c35](https://github.com/softvasco/ledger-core/commit/2662c35a01823a00134b03a467e1e715157cdd6b))
* **postgres:** save outbox messages in the same statement as the events ([e5736bb](https://github.com/softvasco/ledger-core/commit/e5736bb6c87dee87759eff21cac9467241003b1b))
* relay outbox messages to Service Bus ([8c62b7d](https://github.com/softvasco/ledger-core/commit/8c62b7d5a56ed3173136871deda254d1b4b652f9))
* save integration events in the same transaction as the events ([b3b5837](https://github.com/softvasco/ledger-core/commit/b3b583716fcd8a4e7699400e76a94fadf7f06b1b))
* save integration events with the events that raise them ([98684b5](https://github.com/softvasco/ledger-core/commit/98684b56eac1c68e65bd3134d553181a60112f98))
* **sqlserver:** save outbox messages in the append batch ([530082c](https://github.com/softvasco/ledger-core/commit/530082c2f03cc099be4767dd43c7de072cf37b65))
* **storage:** register the outbox store for the chosen database ([88d9d6f](https://github.com/softvasco/ledger-core/commit/88d9d6f951c6950e3d2ec75e60ff2921919d5080))


### Bug Fixes

* **event-store:** check the version once so a stale append writes nothing ([af77961](https://github.com/softvasco/ledger-core/commit/af77961ec242840c57b44fc09a824f599a6e22f3))
* **idempotency:** scope keys to the caller's subject ([52f2615](https://github.com/softvasco/ledger-core/commit/52f26150d9b27d4864ce3767443a866f56bcd2bb))
* **idempotency:** scope keys to the caller's subject ([6e8a8b5](https://github.com/softvasco/ledger-core/commit/6e8a8b56a96a8bea3f4b7970aef4f2ae5e18fa8f))
* **outbox:** stop the sql server cleanup waiting on locked rows ([cc0ac89](https://github.com/softvasco/ledger-core/commit/cc0ac89a3299e29b0e33a7d6fab23b706f020ae8))


### Performance Improvements

* **outbox:** index pending rows and stop cleanup waiting on locks ([4ab6871](https://github.com/softvasco/ledger-core/commit/4ab6871251182d77a4bb418487af0534d1a843f0))
* **outbox:** index the pending rows the relay claims ([24ba5e4](https://github.com/softvasco/ledger-core/commit/24ba5e41ee6c699c0af62378385f6a126f35e363))
* **storage:** index the columns the retention deletes filter on ([94ce484](https://github.com/softvasco/ledger-core/commit/94ce4843566ab4462ea5c81271a54216de6c24db))
