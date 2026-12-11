# Contributing

Thanks for looking. Issues and pull requests are welcome.

## Before you start

For anything bigger than a typo, open an issue first so we can agree on the approach. Design choices that are hard to reverse get an ADR in `docs/adr/`.

## Working on the code

```bash
dotnet build
dotnet test
```

- .NET 10 SDK. Warnings are errors, so the build has to be clean.
- Money is always `decimal`, time comes from `TimeProvider`, never `DateTime.Now`.
- Domain rules live in the Domain project and have unit tests. Anything that touches a database gets an integration test.
- Keep pull requests focused on one change.

## Commits and pull requests

Conventional Commits: `feat:`, `fix:`, `docs:`, `refactor:`, `test:`, `chore:`, with a scope when it helps (`feat(domain): ...`). The pull request title follows the same format, and CI checks it. CI must be green before merge.

## Releases

release-please reads the commits on main and keeps a release pull request open with the next version and the changelog. `feat` bumps the minor version, `fix` the patch, and a `!` or `BREAKING CHANGE:` footer the major. Merging that pull request tags the release. The version lives in `Directory.Build.props`, so don't change it by hand. The same run builds `ghcr.io/softvasco/ledger-core-api` and `ghcr.io/softvasco/ledger-core-admin` from the tag with `dotnet publish -t:PublishContainer`, so there is no Dockerfile to keep in step.
