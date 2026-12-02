# 19. Bearer tokens on the API: scopes for services, roles for people

Date: 2026-11-30

## Status

Accepted

## Context

Until now anyone who could reach the API could open accounts and move money. The back office signs operators in (ADR 0018), but it then called the API with no identity at all, and the projection rebuild routes said in their own summary that nothing guarded them.

Two kinds of caller will use the API. People come through the back office, and the identity provider already gives them a `roles` claim (`ledger-viewer`, `ledger-operator`). Services, mcp-kit first, sign in with client credentials and have no user, so they get scopes instead.

## Decision

- The API validates JWT bearer tokens from one issuer and one audience, set in the `Auth` section (`Authority`, `Audience`, `RequireHttpsMetadata`). A bad section stops the API at start-up instead of answering 401 to everything.
- Three policies:

| Policy | Met by | Used on |
|---|---|---|
| `ledger.read` | scope `ledger.read` or `ledger.write`, role `ledger-viewer` or `ledger-operator` | every route under `/accounts` and `/transfers` |
| `ledger.write` | scope `ledger.write`, role `ledger-operator` | every POST under them |
| `ledger.operate` | role `ledger-operator` only | `/admin/projections` |

- A write implies read, so a POST only has to meet `ledger.write` on top of the group's `ledger.read`. A service holding only `ledger.write` still works.
- No scope grants a rebuild. Emptying a read model is something a person on call decides to do.
- Claims keep their issued names (`MapInboundClaims = false`), and the space-separated `scope` claim is split before matching.
- Health checks and the OpenAPI document stay anonymous. A test walks every mapped route, with the admin routes switched on, and fails if any other route has no policy, so a new endpoint can't ship open by mistake.
- The OpenAPI document declares a `Bearer` scheme, lists 401 and 403 as problem responses, and names each operation's policies in its security requirement (3.1 allows a list there for any scheme).
- The back office saves the tokens in its auth cookie and sends the operator's access token with every API call. That works because its pages render statically, so the request's `HttpContext` is there while the page calls the API (ADR 0017).
- Locally both projects use the same Keycloak realm. The `ledger-admin` client adds `ledger-api` to the audience of its access tokens.

## Consequences

- Tests run the real pipeline behind a test authentication scheme. Every test client is an operator unless the test sets a different caller, so only the authorization tests had to say who is calling.
- Keycloak access tokens last five minutes by default. The back office checks the saved token each time it reads the auth cookie and, within 30 seconds of expiry, trades the refresh token for a new one and rewrites the cookie. If the provider refuses (session ended, refresh token revoked), the operator is signed out and sent back to sign in, instead of getting 401s from the API.
- Two requests that refresh at the same moment both call the token endpoint. Keycloak accepts that by default; with refresh token rotation and reuse detection turned on, the second call would end the session.
- Behind a reverse proxy the issuer the API sees has to match the one in the token, the same as for the back office.
- mcp-kit needs a client-credentials client with the `ledger.read` and `ledger.write` scopes before its tools can call the API again.
