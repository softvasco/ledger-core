# Quality gates

[![ci](https://github.com/softvasco/ledger-core/actions/workflows/ci.yml/badge.svg)](https://github.com/softvasco/ledger-core/actions/workflows/ci.yml)
[![codeql](https://github.com/softvasco/ledger-core/actions/workflows/codeql.yml/badge.svg)](https://github.com/softvasco/ledger-core/actions/workflows/codeql.yml)
[![mutation](https://github.com/softvasco/ledger-core/actions/workflows/mutation.yml/badge.svg)](https://github.com/softvasco/ledger-core/actions/workflows/mutation.yml)
[![zap](https://github.com/softvasco/ledger-core/actions/workflows/zap.yml/badge.svg)](https://github.com/softvasco/ledger-core/actions/workflows/zap.yml)

What blocks a merge, what each check is for, and how to run it before you push. Everything runs on every pull request except mutation testing, which only runs when the domain changes.

| Gate | Workflow | Fails when |
|---|---|---|
| Build | `ci` | any compiler or analyzer warning |
| Tests | `ci` | a test fails, or line coverage is under 80% |
| Architecture | `ci` (part of the tests) | a project references a layer it shouldn't |
| .NET 11 | `ci` | the build or tests break on the next .NET release |
| Secrets | `ci` | gitleaks finds a credential anywhere in the history |
| Mutation | `mutation` | the domain mutation score drops under 85% |
| CodeQL | `codeql` | a security or quality alert, with the `security-and-quality` queries |
| API scan | `zap` | OWASP ZAP reports a failing rule against the OpenAPI document |
| PR title | `pr-title` | the title isn't a Conventional Commit with a lower case summary |

## Build

`Directory.Build.props` turns on nullable, `AnalysisLevel` latest-recommended, code style in the build, and warnings as errors. So a style issue breaks the build the same way a type error does.

```sh
dotnet build -warnaserror
```

## Tests and coverage

The tests need Docker: PostgreSQL, SQL Server and the Service Bus emulator run in Testcontainers.

```sh
dotnet test --coverage --coverage-output-format cobertura --coverage-settings tests/coverage.config --results-directory ./coverage
```

CI merges the Cobertura files with ReportGenerator, writes the summary on the run page and fails under 80% line coverage. `tests/coverage.config` leaves out source-generated code (System.Text.Json serializers, regexes), which was about two thirds of the Infrastructure lines and made the number mean little. With it out, coverage reads around 97%, so 80% is a floor that catches a big untested addition, not a target.

## Architecture

`tests/LedgerCore.ArchitectureTests` checks the layers with NetArchTest:

- the domain depends on nothing but the base library;
- the application layer knows no database, web or broker library;
- infrastructure doesn't reach back into the web layer;
- integration events don't carry domain or application types.

`LedgerCore.Domain.Tests` has one more check that reads the domain assembly's references directly, so a package can't slip in through a type the rules don't name. They run with the other tests.

## .NET 11

The `dotnet-11` job builds and tests against the next release with `-p:DotNetVersion=11`. main stays on .NET 10 LTS; [dotnet-11.md](dotnet-11.md) has what broke and why.

```sh
dotnet build -warnaserror -p:DotNetVersion=11
```

## Mutation testing

Stryker.NET mutates `LedgerCore.Domain` and runs its tests against each mutant. It runs on pull requests that touch the domain or its tests, and every Monday.

```sh
dotnet tool restore
cd tests/LedgerCore.Domain.Tests
dotnet stryker
```

The thresholds are in `stryker-config.json`: under 85% fails. Guard clauses and exception messages are excluded on purpose, and the static currency and IBAN tables can't be mutated at all because static initialisers run once per process. The score was 92.27% when the gate went in. The [write-up](https://softvasco.github.io/2026/12/mutation-testing-a-dotnet-domain-with-stryker/) has how much of that came from exclusions.

## CodeQL

Runs on pull requests, on main and every Monday, with the `security-and-quality` suite. `.github/codeql/codeql-config.yml` ignores `bin` and `obj` and drops two rules that only ever fire on generated code. Alerts show up under the repository's Security tab. I don't run it locally; the CodeQL CLI works, but the workflow is the reference.

## API scan

The `zap` job publishes the API, starts it in Production with no connection strings (so on the in-memory stores) and points the ZAP API scan at `/openapi/v1.json`. No token is sent, so it sees what an anonymous caller sees, which is mostly 401s and the problem details behind them. To run the same scan locally, start the API on port 5080 the way the workflow does, then:

```sh
docker run --rm -t ghcr.io/zaproxy/zaproxy:stable zap-api-scan.py -t http://host.docker.internal:5080/openapi/v1.json -f openapi
```

## Secrets

gitleaks scans the whole history in CI. The same check is worth running before a push:

```sh
gitleaks git .
```

## Pull request titles

Pull requests are merged with a merge commit, not squashed, so release-please builds the changelog from the commits on the branch. The title check keeps the pull request list in the same format, and it is the one rule a contributor without the local commit hook still sees. Allowed types are the ones in `.github/workflows/pr-title.yml`.
