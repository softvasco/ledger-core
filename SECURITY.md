# Security policy

Please report vulnerabilities privately through GitHub Security Advisories ("Report a vulnerability" on the Security tab). Don't open a public issue for security problems.

I'll reply within 7 days. This is a portfolio project and not meant for production money, but I still want to know.

## Threat model

A STRIDE pass over the API, the back office, the event store and the broker. The trust boundaries are the HTTP edge of the API, the back office's sign-in, the databases (events, keys, read models) and the Service Bus topic.

| Threat | Where | What stops it today |
|---|---|---|
| Spoofing | API callers | JWT bearer tokens from one issuer and audience; a bad `Auth` section stops the API at start-up (ADR 0019). |
| Spoofing | Back office | OIDC sign-in, and the operator's own access token is sent to the API, so the API never trusts the back office itself (ADR 0018, 0019). |
| Tampering | Requests | Value objects validate amounts, currencies and IBANs at the edge of the domain; bad input comes back as a 400 problem (ADR 0008). |
| Tampering | Concurrent writes | Appends check the expected stream version, so two writers can't both win. |
| Tampering | Stored personal data | AES-GCM with the account id as associated data: a value edited or copied into another stream fails to decrypt (ADR 0020). |
| Repudiation | Writes | Idempotency keys tie a retried POST to its first response (ADR 0009). Events don't record who sent the command yet. |
| Information disclosure | IBAN | Encrypted in events and snapshots, dropped from read models on forget, never put on integration events (ADR 0016, 0020). |
| Information disclosure | Responses | `nosniff` and a same-origin resource policy on every response; errors are problem details without stack traces. |
| Denial of service | API | A fixed window per client (token subject, then address), 429 with Retry-After; list endpoints cap the page size. |
| Elevation of privilege | Routes | Three policies (read, write, operate). A test walks every mapped route and fails if one has no policy. Projection rebuilds and forgetting personal data are operator only, and the admin routes aren't mapped unless `Admin:Enabled` is set. |

CI backs this up: CodeQL, gitleaks on every push, Dependabot, and an OWASP ZAP scan of the OpenAPI surface that fails on any warning.

Known gaps, in the order I'd close them:

- No actor on events. A command should carry the caller's subject into event metadata, so the history says who moved the money and not only what moved.
- The database user the API runs as can update and delete events. Append-only should be enforced by grants (insert and select only on the events table), not just by the code.
- Service Bus is reached with a connection string. A managed identity with send-only rights on the one topic would remove the shared secret.
- Keys and events share a database unless `LedgerKeys` points somewhere else, which means a restore can bring back a deleted key (ADR 0020).
