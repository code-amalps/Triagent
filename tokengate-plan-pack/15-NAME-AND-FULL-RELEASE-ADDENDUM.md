# 15 - App Name and Full-Release Addendum

This addendum closes gaps in `06-BUILD-PLAN.md` so the finished result is a complete, releasable application, not only a strong demo. Where it conflicts with the earlier files, this file wins.

## A. App name

"TokenGate" is a working name only. Availability has NOT been checked.

Shortlist (all descriptive of metering/gating LLM traffic):
| Name | Idea | Note |
|---|---|---|
| TokenGate | gate in front of tokens | current working name; may collide with existing products |
| LLMeter | LLM + meter | memorable, says what it does |
| Tollgate | pay-per-use checkpoint | common word, likely crowded |
| Spendgate | spend control | leans FinOps only; undersells quality evaluation |
| Meterline | metering layer | neutral |

**Decide before P0**, because the solution, namespaces, Docker images, headers (`x-tg-*`), and key prefix (`tg_`) all derive from it.

Checks before committing (10 minutes):
- GitHub org/repo name free under `code-amalps`
- NuGet and npm package names free
- Domain or GitHub Pages path acceptable
- Quick trademark/web search for software with the same name
- Name reads well in a CV line

Rename procedure if you change it later: one find/replace of `TokenGate` and `tg_`/`x-tg-` prefixes, then rebuild; keep the prefix in a single constants class from P1 so this stays a one-file change.

## B. Gaps found and added tasks

### P6b - Dashboard auth, tenant and user management (4-5 days, after P6)
- Dashboard login. MVP: admin-key login screen; v1.0: OIDC (Entra ID) via `Microsoft.Identity.Web`, with a local-accounts fallback for self-hosters
- Roles: `admin` (everything), `viewer` (read-only dashboards)
- Tenant and team CRUD UI; key management UI with one-time secret reveal, revoke, last-used timestamp
- Admin audit log table and page (who changed routing, pricing, budgets, keys)
- First-run setup wizard: create admin, first tenant, first key, copy-paste sample snippet
- Acceptance: unauthenticated users cannot reach any admin API or page; viewer cannot mutate; audit entries written for every mutation (tested)

### P7b - Data export and API docs (2 days, with P7)
- CSV/JSON export from usage and requests views (respecting filters and redaction)
- OpenAPI document published at `/openapi.json` with an interactive reference page (Scalar or Swagger UI) for both public and admin APIs
- Acceptance: exported totals equal dashboard totals for the same filter (test)

### P8b - Compatibility hardening (2-3 days, with P8)
- Verify and test: tool calls and parallel tool calls (streaming and non-streaming), JSON mode / structured outputs, `n>1` passthrough (uncached), vision/image content parts passthrough (uncached by default), `/v1/embeddings`, Azure `api-version` handling, `stop`, `logprobs` passthrough
- Compatibility matrix table in README with tested SDK versions (official .NET and Python OpenAI SDKs, plus one agent client)
- Acceptance: matrix tests green in CI; unsupported features fail with a clear OpenAI-format error, never silently

### P10b - Multi-instance and Kubernetes (3-4 days)
- Make correctness safe with 2+ instances: Redis-backed budget counters (already), config change propagation via DB version polling or Redis pub/sub, per-instance writer with idempotent inserts keyed by request ULID
- Helm chart (API, UI, optional Redis), probes, resource requests/limits, HPA, PodDisruptionBudget, non-root security context
- Acceptance: kind/minikube smoke test (documented; run in CI if feasible) with 2 replicas shows consistent budgets and cache hits across instances

### P10c - Operations and production readiness (2-3 days)
- Defined SLOs (e.g. availability, gateway overhead p95) and matching alert rules
- Metrics dashboards for the gateway itself (Grafana JSON or Azure workbook)
- DB migration strategy: migrations run as a separate job; backward-compatible two-step migrations; documented rollback
- Backup and restore runbook; retention and archival notes
- Provider key rotation procedure; config export/import for disaster recovery
- Graceful degradation matrix documented (Redis down, DB down, provider down, judge down)
- Acceptance: runbook dry-run executed once and results noted

### P10d - Release engineering and community (2 days)
- SemVer policy, `CHANGELOG.md` (Keep a Changelog), GitHub Releases automated from tags
- Images published to GHCR with SBOM and provenance attestation; version shown in `/healthz` and dashboard footer
- Upgrade guide between versions; supported-versions note
- `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, `SECURITY.md`, issue and PR templates, `ROADMAP.md`
- Docs site (GitHub Pages with MkDocs or DocFX): quickstart, concepts, configuration, API, deployment, benchmarks
- Acceptance: tag `v1.0.0` produces release notes, images, and docs site automatically

## C. Updated phase order

P0, P1, P2, P3, P4, P5, P6, **P6b**, (tag v0.1.0), P7 + **P7b**, P8 + **P8b**, P9, P10 + **P10b, P10c, P10d**, (tag v1.0.0), optional P11.

## D. Definition of "full application" (v1.0.0)

- [ ] Installable in under 10 minutes (compose) and deployable (Container Apps and Helm)
- [ ] Secure by default: authenticated dashboard, roles, audit log, hashed keys, tenant isolation
- [ ] Compatible: tested against official SDKs; compatibility matrix published
- [ ] Observable and operable: SLOs, alerts, runbook, backup/restore, migration strategy
- [ ] Measured: published benchmark report with limitations
- [ ] Documented: README, docs site, API reference, configuration reference
- [ ] Maintainable: CI, changelog, release automation, contribution guide
