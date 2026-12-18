# Changelog

## [0.6.0](https://github.com/softvasco/ledger-core/compare/v0.5.0...v0.6.0) (2026-12-18)


### Features

* **api:** load shared settings from app configuration ([fd89919](https://github.com/softvasco/ledger-core/commit/fd89919cec2954df82f4e62dab31d7dcc080ef22))
* **api:** read ledger secrets from key vault when a vault is set ([ef64e36](https://github.com/softvasco/ledger-core/commit/ef64e36d0d2aad2d1455d422f2501b099310ca85))
* **api:** settings from app configuration, secrets from key vault ([4a5df71](https://github.com/softvasco/ledger-core/commit/4a5df718be59f1bb3939a642cae5f2c628c492af))
* **apphost:** run the app configuration emulator for the api ([366904d](https://github.com/softvasco/ledger-core/commit/366904d8600a8344ea847ed8bd47f44a5640f0fe))
* **event-store:** let an append carry messages for other services ([917431c](https://github.com/softvasco/ledger-core/commit/917431c2ff9b68263f7d853275d932432eb32ae3))
* **health:** report a stalled relay or an old outbox backlog ([144bb53](https://github.com/softvasco/ledger-core/commit/144bb5379ff99703d93687f55f233077d095ad39))
* **messaging:** relay outbox messages to the events topic ([1cf2b7e](https://github.com/softvasco/ledger-core/commit/1cf2b7ee791f50896dee7daa4e7aae0bf67b7ada))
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
