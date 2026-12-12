# Security notes

TokenGate handles gateway credentials, provider credentials, prompts and completions. The
security posture below is what the repository actually implements and tests.

## Threat model and controls

| Threat | Control | Evidence |
|---|---|---|
| Cross-tenant cache leakage | Tenant id is part of every exact and semantic key and every Redis prefix | `TenantIsolationTests`, cache tests |
| Stolen gateway key | Keys are stored as SHA-256 hashes, shown once, revocable, optionally budgeted and rate-limited | `AccessApiTests`, `AdminApiTests` |
| Provider keys exposed | Provider keys come from environment or Key Vault; never stored in the database or echoed in errors | provider adapters, config review |
| Sensitive data in logs | Redaction before persistence; no prompt bodies in application logs; per-key logging opt-out | `docs/REDACTION.md`, redaction tests |
| Prompt injection via cached content | Cache keys bind tenant, system prompt hash and tool set; semantic reuse never crosses those boundaries | cache key tests, semantic guard tests |
| Budget bypass | Server-side accumulation, tenant taken from the authenticated principal, admin routes require an admin key | budget tests, auth tests |
| SSRF through provider URLs | `Providers:AllowedHosts` allowlist validated at startup and on every admin routing update; non-HTTPS only for loopback | `ProviderHostPolicyTests` |
| DoS | Request body ceiling, per-key token bucket, request timeout, bounded telemetry queue with drop counters, circuit breaker | `HardeningTests`, resilience tests |
| Poisoned cache | Purge endpoint, `x-tg-cache: refresh`, TTLs, no caching of non-200 or disallowed finish reasons | cache tests |
| Judge manipulation | The judge receives data as quoted content with instructions to ignore embedded directives; strict JSON schema | evaluation tests |

## Checklist for v1.0.0

- [x] Secrets only via environment or Key Vault; `.env` is gitignored; CI includes secret scanning.
- [x] Cross-tenant cache isolation test passing.
- [x] Redaction corpus and known gaps documented in `docs/REDACTION.md`.
- [x] Rate limiting and request size limits enabled by default.
- [x] Admin endpoints require an admin key; viewer keys are read-only; gateway keys are rejected.
- [x] Provider host allowlist enforced at startup and on admin updates.
- [x] Dependency vulnerability check clean (`dotnet list package --vulnerable --include-transitive`).
- [x] Security notes, limitations and operational guidance are in the README and `docs/`.
- [x] Containers run as non-root (API `appuser`, dashboard unprivileged nginx on 8080).
- [x] CI builds and scans container images (Trivy) and validates the Bicep template.

## Residual risks

- The shipped `appsettings.json` contains **development-only** bootstrap keys and a dev user-hash
  secret. They are safe only because they are documented and must be replaced in production.
  The Azure template generates random keys and stores them in Key Vault.
- Rate limiting is process-local; see `docs/LIMITATIONS.md`.
- Redaction is pattern-based and best-effort. Do not treat it as a guarantee that prompts are
  free of personal data.
- The demo Azure topology uses public ingress, a public SQL endpoint with the Azure-services
  firewall rule and deployment-history parameters. It is not a hardened production topology.
- No external penetration test or formal threat-model review has been performed. The table above
  maps intended controls to tests, not to an independent audit.

## Reporting a vulnerability

Do not open a public issue for a suspected vulnerability. Contact the repository owner with a
description, reproduction steps and impact. Please allow time for a fix before disclosure.
