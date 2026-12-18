# Limitations and non-goals

This file records what TokenGate does **not** prove, so the rest of the documentation can stay
precise. It is updated as gaps close.

## Verification gaps

| Area | Status | Detail |
|---|---|---|
| Real-model benchmark | Not executed | The capped probe exists (`./scripts/bench.ps1 -Mode real`) but this environment has no provider credentials and the P14 autopilot approval variables (`TOKENGATE_AUTOPILOT_APPROVE_REAL`, `BENCH_SPEND_CAP_USD` and all `TOKENGATE_BENCH_*` variables) were absent (`docs/operations/2026-12-18-p14-preflight.md`). The safe refusal check exited 1 before any request; no dry-run projection was produced in P14 because the cap variable was absent, and no request was sent. The P13 fake-env projection was a dry run only and sent no requests. All committed benchmark numbers are from the deterministic mock harness. |
| Real embedding sweep | Not executed | Semantic cache and tuner support `OpenAICompat`/`AzureOpenAI` with unit tests using a fake HTTP handler, but no real-provider embedding sweep was run. P14 preflight found all `TOKENGATE_EMBEDDINGS_*` and approval variables absent; the real-provider tuner refused before any request (exit 1) and no `semantic-tuning-real.*` files exist. `docs/benchmark/semantic-tuning.md` is the deterministic mock embedder result only. |
| Docker image build | Not executed locally | Docker Desktop was unavailable in the development environment. Dockerfiles are checked in and CI builds and scans them; `.github/workflows/verify-docker.yml` (dispatch + weekly) adds a compose smoke test (seed, 50 requests, dashboard totals), but it was not executed in P13 or P14 because `gh` was unavailable and the Docker daemon was not running. No local image digest or compose smoke result is recorded. |
| Redis Stack HNSW | Not executed locally | The semantic cache falls back to the in-memory brute-force index. The Redis Stack path is covered by unit tests with fakes and an opt-in Testcontainers live test; the live test and the `verify-docker` job that runs it have not executed successfully here. |
| SQL Server schema | LocalDB only | Migrations, backup and restore were executed against SQL Server 2025 LocalDB (`docs/operations/2026-12-14-p10c-rehearsal.md`). Azure SQL, failover and a production-sized database are not verified. |
| Azure deployment | Dry-run only | `deploy/azure/main.bicep` compiles with Bicep 0.49.2 and the deploy script validates before calling Azure. A read-only `azure-whatif` workflow is checked in, gated on repository secrets, but was not executed: P14 preflight found `gh`, `az` and Azure credentials absent. No subscription was used, so no deployed URL, what-if result, alert firing or screenshot is claimed. |
| SLOs and alerts | Template-validated only | The four scheduled-query alerts and the action group compile and are documented, but no alert was fired against live telemetry. The rehearsal is a functional check, not an SLO measurement. |
| Kubernetes / Helm | Template-validated only | `helm lint`, `helm template` and kubeconform schema validation (Kubernetes 1.31) pass for the default values and for external-secret/ingress/Redis-disabled variants. The kind 2-replica smoke test (`deploy/kind/smoke.ps1`) was not executed here because no Docker daemon, `kind` or `helm` was available (all absent again in P14 preflight); the `verify-docker` workflow includes a kind job but it has not run yet. |
| Engram joint benchmark (P11) | Mock scaffold only | Task-set validation, E0/E1 protocol scripts, TokenGate request attribution/queries and report generator are implemented and tested against the mock provider only (`docs/benchmark/engram-mock.md`). Engram was not installed or called and no coding-agent measurement was made; P14 intentionally left the real run as a HUMAN step (`bench/engram/README.md`). |
| Demo GIF and fresh screenshots | Not recorded | `docs/img/demo.gif` does not exist and the committed screenshots were not refreshed. P14 preflight found `ffmpeg` and Playwright absent and the Docker daemon unavailable; capture steps are in `docs/PUBLICATION.md`. |
| Entra ID / OIDC | Deferred | Bootstrap keys and database keys are implemented. Enterprise SSO is on the roadmap, not in the current auth path. |
| P13/P14 CI verification workflows | Not executed | `.github/workflows/verify-docker.yml` and `.github/workflows/azure-whatif.yml` parse as YAML and are checked in, but `gh` was unavailable in P13 and P14 (and the Docker daemon was unavailable in P14), so no workflow run was dispatched or observed. No run URL or artifact exists. |
| GitHub release automation | Verified in Actions | Release run [49258345864](https://github.com/code-amalps/Triagent/actions/runs/49258345864) verified the tag, published multi-arch images with SBOM/provenance and created the [v1.0.0 Release](https://github.com/code-amalps/Triagent/releases/tag/v1.0.0). Index digests are recorded in `docs/operations/2026-12-14-p10d-release.md`. No local `docker run` was possible. |
| GitHub Pages deployment | Verified | <https://code-amalps.github.io/Triagent/> is published by `.github/workflows/docs.yml` (Pages build type `workflow`). The `github-pages` environment allows the `development` branch and `v*` tags; the tag deployment was rerun successfully as attempt 2 of run [49258345884](https://github.com/code-amalps/Triagent/actions/runs/49258345884). |

## Benchmark and load-test scope

- The P9 benchmark replays the real gateway classes with a **simulated provider at 0 ms
  latency**. It measures cache, routing, trimming, pricing and cache correctness. It does not
  measure provider latency, model quality, provider prompt-cache behaviour or production bills.
- Quality is **answer-label agreement**, a false-reuse check on synthetic labels. It is not
  LLM-as-judge answer quality. A real run is required before making quality claims.
- W2 has zero cache hits by design: every question is unique, so only routing reduces cost.
- The load test is a **single-machine loopback** run with the mock provider and rate limiting
  disabled. It measures gateway overhead and stability, not network, TLS, container or provider
  capacity.
- Semantic latency is dominated by the in-memory brute-force index in the mock run; Redis Stack
  HNSW numbers would differ and were not measured here.

## Behavioural limits

- **Rate limiting is per process.** With N replicas a key can send roughly N times the configured
  rate. Use an external limiter or a shared store before relying on hard quotas at scale.
- **Routing propagation is eventually consistent.** A replica applies a remote admin update on its
  next poll (`Cluster:ConfigSyncSeconds`, default 5 s). During that window two replicas can route
  the same alias differently.
- **The Helm chart defaults target a single-node demo.** SQLite on a ReadWriteOnce volume is
  readable by both replicas on one node, but not from pods on different nodes; use SQL Server for
  a multi-node cluster. The bundled Redis is plain Redis, so the chart disables the semantic cache
  by default.
- **Semantic cache sharing** requires Redis Stack. A plain Redis instance or memory provider
  gives each replica its own semantic index, so cross-replica reuse is not guaranteed.
- **Spend counters** are best-effort under hard concurrency; budgets can overshoot by in-flight
  requests. The admin UI and reconciliation reports are the source of truth.
- **Telemetry is asynchronous.** A crash can lose buffered request rows. The writer exposes drop
  and failure counters; it does not replay them.
- **Payload logging and redaction are best-effort.** Redaction covers common patterns only; it
  does not guarantee PII removal. Keys can opt out of payload logging.
- **No multi-region failover.** The gateway is designed to run multiple replicas in one region;
  cross-region routing and disaster recovery are out of scope.
- **No OpenTelemetry GenAI semantic-convention spans.** Azure Monitor request/dependency
  telemetry is exported when configured; model-level spans and token attributes are not.
- **Streaming shutdown** waits for in-flight work up to the shutdown timeout; very long streams
  can be cut off at that boundary.
- **Provider compatibility** is limited to the matrix in the README. Unsupported OpenAI features
  fail with a structured error rather than being silently ignored.
- **Azure template is a demo.** Public ingress, a Basic Redis tier, the Azure-services SQL
  firewall rule and deployment-history secrets are deliberate simplifications. A production
  deployment needs private networking, managed identities end to end, secret rotation and a
  reviewed network topology.

## Non-goals

- Being a drop-in replacement for every OpenAI endpoint (audio, images, files, batches and
  assistants are out of scope).
- Training or hosting models.
- A general-purpose API gateway or WAF.
- Billing-grade invoicing; costs are an attribution aid.
