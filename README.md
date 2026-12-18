# TokenGate

[![CI](https://github.com/code-amalps/Triagent/actions/workflows/ci.yml/badge.svg?branch=development)](https://github.com/code-amalps/Triagent/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/code-amalps/Triagent)](https://github.com/code-amalps/Triagent/releases)
[![Docs](https://img.shields.io/badge/docs-code--amalps.github.io%2FTriagent-informational)](https://code-amalps.github.io/Triagent/)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

TokenGate is an OpenAI-compatible LLM gateway. Point an existing OpenAI SDK at it by changing
only the base URL and key, and get response caching, cost-aware model routing, token and cost
attribution, budgets, prompt logging with redaction, and LLM-as-judge quality evaluation.

> **Status:** P0-P10d complete and TokenGate 1.0.0 is the first stable release
> ([GitHub Release](https://github.com/code-amalps/Triagent/releases/tag/v1.0.0)). P12-P14 are the
> evidence close-out: [Claims register](docs/CLAIMS.md), [local verification record](docs/operations/2026-12-17-verification.md),
> [P13 evidence record](docs/operations/2026-12-17-p13-autopilot.md),
> [P14 preflight record](docs/operations/2026-12-18-p14-preflight.md),
> [spend ledger](docs/operations/spend-ledger.json) and
> [publication kit](docs/PUBLICATION.md). P13 added manual/weekly CI verification workflows
> (`verify-docker`, `azure-whatif`) and a mock-tested Engram benchmark scaffold. P14 preflight
> (2026-12-18) confirmed `gh`, the Docker daemon, `kind`, `helm`, `az`, `ffmpeg`, Playwright and all
> real-provider/embedding credentials were unavailable or absent, so CI verification, real
> benchmark/embedding runs, Azure what-if and the demo GIF remain blocked; only the local gate and
> documentation audit ran, with zero real-provider spend. See [Limitations](docs/LIMITATIONS.md) for
> verification gaps and [CHANGELOG.md](CHANGELOG.md) for the release contents.

## Progress

| Phase | Scope | Status | Tag |
|---|---|---|---|
| P0 | Foundations, CI, compose, health check | Done | `p0-done` |
| P1 | OpenAI-compatible core proxy, streaming | Done | `p1-done` |
| P2 | Usage, pricing, persistence, async writer | Done | `p2-done` |
| P3 | Exact cache, tenant isolation, fail-open | Done | `p3-done` |
| P4 | Routing, fallback, resilience, experiments | Done | `p4-done` |
| P5 | Budgets, spend counters, alerts | Done | `p5-done` |
| P6 | Angular dashboard, charts, themes | Done | `p6-done` / `v0.1.0` |
| P6b | Dashboard auth, roles, audit log, setup | Done | `p6b-done` |
| P7 | Payload logging, redaction, evaluation | Done | `p7-done` |
| P7b | CSV/JSON exports, OpenAPI reference | Done | `p7b-done` |
| P8 | Semantic cache, trimming, token policies | Done | `p8-done` |
| P8b | Compatibility hardening and SDK matrix | Done | `p8b-done` |
| P9 | Benchmark harness and report | Done | `p9-done` |
| P10 | Hardening, deployment, docs | Done | `v1.0.0` |
| P10b | Multi-instance and Helm | Done | `p10b-done` |
| P10c | Operations and production readiness | Done | `p10c-done` |
| P10d | Release engineering and community | Done | `p10d-done` |
| P12 | Evidence close-out and publication | Done | `p12-done` |
| P13 | Verification workflows, Engram scaffold, publication audit | Done | `p13-done` |
| P14 | External verification execution attempt | Blocked on missing `gh`/Docker/real-provider prerequisites; local docs audit complete | `p14-done` |
| P11 | Optional Engram joint benchmark | Scaffolded; mock-provider test only; real run is a human step | not tagged |

## Documentation

| Document | Contents |
|---|---|
| [Architecture](docs/ARCHITECTURE.md) | Components, request pipeline, caching, routing, failure behaviour |
| [Configuration](docs/CONFIGURATION.md) | Every setting, default and environment override |
| [Runbook](docs/RUNBOOK.md) | Operations, incident playbooks, key rotation, backup and restore |
| [Migrations](docs/MIGRATIONS.md) | Migration sets, Helm Job, rollback and expand/contract |
| [SLOs](docs/SLO.md) | Objectives, error budgets and alert thresholds |
| [Dashboards](docs/DASHBOARDS.md) | Gateway health payload and Azure Monitor panels |
| [Degradation](docs/DEGRADATION.md) | What each dependency failure does and how to recover |
| [Upgrading](docs/UPGRADING.md) | Upgrade order, compatibility and rollback |
| [Releasing](docs/RELEASING.md) | SemVer policy, tags, images, SBOM and Pages |
| [Changelog](CHANGELOG.md) | Release history |
| [Roadmap](ROADMAP.md) | Direction and non-goals |
| [Contributing](CONTRIBUTING.md) | Build, test and pull-request rules |
| [Security policy](SECURITY.md) | Supported versions and private reporting |
| [P10c rehearsal](docs/operations/2026-12-14-p10c-rehearsal.md) | Executed migrate/backup/restore run with observed output |
| [P10d release](docs/operations/2026-12-14-p10d-release.md) | v1.0.0 gate fixes, image digests and Pages deploy |
| [P12 verification](docs/operations/2026-12-17-verification.md) | Local verification run: executed checks and explicit skips |
| [P13 evidence record](docs/operations/2026-12-17-p13-autopilot.md) | P13 executed checks, blockers and exact human commands |
| [P14 preflight record](docs/operations/2026-12-18-p14-preflight.md) | P14 tool/env preflight, blocked steps, exact human commands and final local gate |
| [Spend ledger](docs/operations/spend-ledger.json) | Real-provider spend ledger for this session (`$0.00`; cap absent) |
| [Engram harness](bench/engram/README.md) | P11 scaffold protocol, task format and human run steps |
| [Engram mock scaffold report](docs/benchmark/engram-mock.md) | Mock-provider harness validation; **not** an Engram measurement |
| [Claims register](docs/CLAIMS.md) | Every public claim, its evidence, status and allowed wording |
| [Publication kit](docs/PUBLICATION.md) | GIF capture plan, CV bullets and LinkedIn draft tied to claims |
| [Security notes](docs/SECURITY.md) | Threat model, controls, checklist and residual risks |
| [Limitations](docs/LIMITATIONS.md) | What is verified, what is not, and non-goals |
| [Benchmark report](docs/benchmark/REPORT.md) | Generated P9 mock report, CIs, raw CSVs and charts |
| [Semantic tuning](docs/benchmark/semantic-tuning.md) | Mock threshold sweep with precision, recall and false reuse |
| [Trimming evaluation](docs/benchmark/trimming-eval.md) | Synthetic prompt-trimming corpus and retention results |
| [Azure deployment](deploy/azure/README.md) | Bicep template, dry-run and demo topology |
| [Helm chart](deploy/helm/tokengate/README.md) | Kubernetes install, multi-replica caveats and the kind smoke test |
| [Demo script](docs/DEMO.md) | Three-minute walkthrough and screenshot map |


## Why

Teams with several GenAI features face unattributed spend, repeated expensive calls, and no
way to tell whether quality changed after a prompt or model change. TokenGate sits in front of
the provider and makes those trade-offs visible and controllable.

## Architecture and request flow

The [architecture document](docs/ARCHITECTURE.md) describes each component, the cache scope hash,
routing and fallback, and failure behaviour.

```text
OpenAI SDK / app
      |
      v
TokenGate API -> auth + rate limit -> trim -> route (alias/policy/experiment)
      -> exact cache -> semantic cache (optional) -> provider + fallback chain
      -> response (SSE or JSON) + x-tg-cache / x-tg-model-used / x-tg-cost-usd
      -> async metering, redacted payload log, judge evaluation, budgets and alerts
      -> Angular dashboard (spend, savings, requests, evaluations, budgets)
```

Core depends only on domain abstractions; providers, caches, persistence, workers, evaluation and
the benchmark tool are separate projects. Cache and telemetry failures fail open, and the tenant
id is part of every cache key and Redis prefix.

## Quickstart

### Fresh clone (local)

Prerequisites: .NET SDK 10, Node.js LTS (dashboard), Docker Desktop (optional, for Redis Stack).

```powershell
git clone https://github.com/code-amalps/Triagent.git TokenGate
cd TokenGate
./scripts/dev-up.ps1              # starts Redis when Docker is available, then the API on :8080
./scripts/seed.ps1                # optional: seed demo tenant, keys and prices
Invoke-RestMethod http://localhost:8080/healthz
```

Without Docker the API still runs with the in-memory cache and SQLite:

```powershell
dotnet run --project src/TokenGate.Api --urls http://localhost:8080
```

Dashboard in a second shell (the dev proxy forwards `/admin` and `/v1` to `:8080`):

```powershell
cd web/tokengate-ui
npm ci
npm start                         # http://localhost:4200
```

Compose runs Redis Stack, the API and the dashboard together:

```powershell
docker compose -f deploy/docker-compose.yml up --build
# API http://localhost:8080, dashboard http://localhost:8081
./scripts/seed.ps1
```

Send a request with the development key:

```powershell
$body = @{
  model = 'tg-auto'
  messages = @(@{ role = 'user'; content = 'hello' })
} | ConvertTo-Json

Invoke-RestMethod http://localhost:8080/v1/chat/completions `
  -Method Post `
  -Headers @{ Authorization = 'Bearer tg_live_dev_only_change_me' } `
  -ContentType 'application/json' `
  -Body $body
```

The response carries `x-tg-cache`, `x-tg-model-used` and `x-tg-cost-usd` so the routing and
cost decisions are visible without the dashboard. The development keys in `appsettings.json` are
documented placeholders; replace them before exposing the gateway.

### Deployed setup

Release tags publish multi-arch images with SBOM/provenance to GHCR
(`ghcr.io/code-amalps/tokengate-api` and `ghcr.io/code-amalps/tokengate-ui`). Pin a version tag
or digest rather than `latest`.

Azure Container Apps demo (Bicep provisions Container Apps, Azure SQL, Redis, Key Vault,
Log Analytics and Application Insights):

```powershell
./deploy/azure/deploy.ps1 -DryRun     # template validation, no Azure credentials needed
$env:TOKENGATE_SQL_PASSWORD = '<long random password>'
./deploy/azure/deploy.ps1 -ResourceGroup tokengate-demo -Location swedencentral `
  -ImageApi ghcr.io/code-amalps/tokengate-api:1.0.0 `
  -ImageUi ghcr.io/code-amalps/tokengate-ui:1.0.0
```

Kubernetes with the Helm chart:

```bash
helm upgrade --install tokengate deploy/helm/tokengate \
  --namespace tokengate --create-namespace \
  --set api.image.tag=1.0.0 --set ui.image.tag=1.0.0
```

See the [Azure deployment notes](deploy/azure/README.md) and [Helm chart README](deploy/helm/tokengate/README.md)
for prerequisites, secrets and caveats. The Azure deployment and live alerts were **not**
executed in this repository's development environment; see [Limitations](docs/LIMITATIONS.md).

## Features

| Area | Feature | Status and evidence |
|---|---|---|
| OpenAI compatibility | Chat completions (JSON + SSE), tools, structured outputs, vision, `n`, stop/logprobs, embeddings, `/v1/models`, Azure deployment paths | Implemented and covered by API/provider tests and two sample SDK clients |
| Caching | Exact cache with tenant-scoped keys, fail-open timeout, TTL and purge | Implemented; mock benchmark measured |
| Semantic cache | Scope hash, numeric guard, tenant-scoped in-memory index and opt-in Redis Stack HNSW | Implemented; live Redis path requires Docker and is recorded in the verification doc |
| Routing | Aliases, policies, experiments, fallback chains, retries and circuit breaker | Implemented; routing effect measured in the mock benchmark |
| Trimming | History window, duplicate context removal, system prompt stabilization, per-route output cap | Implemented; synthetic trimming evaluation recorded |
| Budgets and spend | Server-side budgets, soft alerts, hard stop, usage/pricing, reconciliation | Implemented and tested |
| Quality evaluation | LLM-as-judge worker, feedback, A/B comparison with bootstrap confidence intervals | Implemented and tested; real-model judge probe is scripted but not executed here |
| Observability | Request metering, admin health endpoint, CSV/JSON exports, Azure Monitor OpenTelemetry hook | Implemented; alert templates validated, live firing not tested |
| Security | Hashed keys, roles, audit log, SSRF guard, redacted payload logging, rate limits | Implemented; threat model in [Security notes](docs/SECURITY.md) |
| Dashboard | Angular console for overview, spend, cache/routing, requests, evaluations, budgets, access, audit and settings | Implemented with screenshots and 10 passing tests |
| Deployment | Compose, non-root images, Helm chart, Azure Bicep, kind smoke script | Images built in CI; local Docker/kind checks are environment-gated (see verification record) |

## How it works

1. **Authenticate and meter:** a gateway key identifies the tenant and app; usage and cost are
   recorded asynchronously so telemetry never blocks a response.
2. **Trim and route:** deterministic trimming reduces the prompt, then aliases, policies and
   experiments resolve the deployment. Results are cached per resolved deployment and cache scope.
3. **Cache safely:** the exact cache is checked first. Semantic reuse is scoped by system prompt,
   history, tools, response format and deployment, and a numeric/identifier mismatch never reuses.
4. **Call the provider with fallback:** retries and a circuit breaker protect the provider call;
   streaming responses pass through and usage is taken from the stream or flagged as estimated.
5. **Evaluate and govern:** budgets are enforced before dispatch; redacted payloads and sampled
   judge scores feed the dashboard and the A/B evaluation statistics.

## Configuration

All settings and defaults are listed in the [configuration reference](docs/CONFIGURATION.md).
Configuration comes from `src/TokenGate.Api/appsettings.json`, environment variables using `__`
(for example `Embeddings__Provider=AzureOpenAI`, `Cache__SemanticThreshold=0.95`) and command-line
arguments. Secrets belong in environment variables or a secret store, never in the repository.
See the [configuration section](docs/CONFIGURATION.md#embeddings) for the real embedding provider
options, and `.env.example` for placeholders.

## Repository layout

| Path | Purpose |
|---|---|
| `src/TokenGate.Api` | Minimal API host, endpoints, middleware |
| `src/TokenGate.Core` | Domain models, pipeline abstractions, pricing, budgets |
| `src/TokenGate.Providers` | Mock, OpenAI-compatible and Azure OpenAI adapters |
| `src/TokenGate.Cache` | Exact and semantic cache implementations |
| `src/TokenGate.Persistence` | EF Core DbContext, migrations, repositories |
| `src/TokenGate.Workers` | Async writer, eval worker, rollup, alerts |
| `src/TokenGate.Evaluation` | Judge prompts, scoring, comparison statistics |
| `src/TokenGate.Benchmark` | Workload generator, benchmark runner, tuners and Engram report generator |
| `src/TokenGate.LoadTest` | Dependency-free HTTP load generator |
| `bench/engram` | Optional Engram joint-benchmark task format, protocol docs and example task set |
| `deploy` | Compose topology, Azure Bicep template, Helm chart and deploy scripts |
| `web/tokengate-ui` | Angular dashboard |

## Dashboard

The Angular admin console lives in `web/tokengate-ui`. Run the API, seed demo traffic, then
start the dev server; the dev proxy forwards `/admin` and `/v1` to `http://localhost:8080`.

```powershell
dotnet run --project src/TokenGate.Api --urls http://localhost:8080
./scripts/dashboard-seed.ps1          # in a second shell
cd web/tokengate-ui
npm install
npm start                             # http://localhost:4200
```

Pages: Overview, Spend breakdown, Cache & routing, Requests explorer, Evaluations, Budgets &
alerts, Tenants & teams, Audit log and Settings (keys, pricing, routing JSON). Request details show
redacted prompt/response payloads, judge scores and user feedback. Evaluations compares prompt
variants with bootstrap confidence intervals, score distributions and worst examples. Sign in with
an admin key to manage the gateway, or a viewer key for read-only dashboards. The shell shows the
active role and key prefix; **Sign out** clears the key. If the API has no admin key yet, the app
opens the first-run wizard instead, creates the first tenant and admin key, and shows that key
once. The development admin key from `appsettings.json` is still offered as a one-click sign-in
while `Auth:DevAdminKey` is configured.

Overview and Requests export the current filter as CSV or JSON. Usage exports contain the same
summary or time-series rows the dashboard renders, so totals reconcile with the visible metrics.
Request exports are capped at 10,000 rows and include only redacted payload copies, never raw
prompt or response text.

### Semantic cache and prompt trimming

The exact cache stays the first lookup. When `Cache:SemanticEnabled` is on, an eligible request
is embedded and matched against the tenant's indexed entries; only the last user message may
vary, while the system/developer prompts, earlier conversation history, tools, response format
and resolved deployment are part of an exact scope hash. A mismatch in numbers or identifiers
(for example `order 100` vs `order 200`) never reuses. Hits return `x-tg-cache: HIT-SEMANTIC`, the
cosine score in `x-tg-similarity`, zero cost and the saved token count. The in-memory index is the
default; Redis Stack HNSW is opt-in, and any index failure fails open to the provider.

The tuner in `src/TokenGate.Benchmark` sweeps thresholds over
`docs/benchmark/semantic-pairs.json` (240 labeled pairs, 120 reusable and 120 must-not-reuse
across 12 support categories). The committed mock run chooses `0.93`: precision 100.00%, recall
34.17% and false-reuse 0.00%. Those numbers are for the deterministic mock embedder, not a
production embedding model; the low recall is reported rather than hidden. See
`docs/benchmark/semantic-tuning.md` and `.csv`, and regenerate with
`./scripts/semantic-tune.ps1`. The same tuner accepts a real embedding provider through
`-Provider OpenAICompat` or `-Provider AzureOpenAI` with `TOKENGATE_EMBEDDINGS_*` environment
variables and writes a separate `semantic-tuning-real.md`/`.csv`; no real-provider sweep result is
committed because no provider credentials are configured here. P14 preflight on 2026-12-18 also
found all `TOKENGATE_EMBEDDINGS_*` variables and `TOKENGATE_AUTOPILOT_APPROVE_REAL` absent; the
real-provider tuner refused before any request and no `semantic-tuning-real.*` files were created.
The gateway configures the same
providers under `Embeddings` (`Mock` by default). Semantic cache, trimming and tuning figures are
from the **deterministic mock harness with a simulated provider** unless explicitly labelled
real-model.

Trimming runs before routing and caching so the reduced prompt is what gets billed and cached.
History window, duplicate-context removal, system-prompt stabilization and per-route `max_tokens`
each have an independent toggle. On the synthetic six-scenario corpus the history window alone
removed 53.8% of prompt tokens and all policies together removed 56.1%, with structural retention
in 6/6 scenarios; `docs/benchmark/trimming-eval.md` records every policy and its limits. Structural
retention is not an answer-quality claim; the P9 benchmark owns that comparison.

## Benchmark

`./scripts/bench.ps1` replays the gateway pipeline over three seeded synthetic workloads (W1
support FAQ, W2 RAG Q&A, W3 mixed enterprise) and writes
[`docs/benchmark/REPORT.md`](docs/benchmark/REPORT.md), raw per-request CSVs, per-seed summaries,
bootstrap confidence intervals and SVG charts. The figures below come from that generated report
(six conditions, three seeds, **deterministic mock harness, simulated provider** at the mock
price table) and are not production claims:

| Workload | C0 cost/request | C5 cost/request | Cost reduction | Cache hit | Answer-label agreement |
|---|---|---|---|---|---|
| W1 support FAQ (1,000 requests) | $0.0000519 | $0.0000026 | 95.0% | 79.9% | 100.00% |
| W2 RAG Q&A (600 requests) | $0.0005542 | $0.0003941 | 28.9% | 0.0% | 100.00% |
| W3 mixed enterprise (1,000 requests) | $0.0001905 | $0.0000597 | 68.7% | 40.0% | 100.00% |

Isolated levers show where the saving comes from: exact caching alone cut W1 cost by 65.7% at a
65.7% hit rate; adding semantic reuse raised W1 to 77.0% cost reduction; routing alone cut W2 by
28.9% by sending short prompts to the cheap deployment; trimming alone cut W3 prompt tokens by
23.8% and cost by 19.3%. Semantic false reuse was 0.00% on every workload. Answer-label agreement
is a cache-correctness check on synthetic labels, not judged answer quality, and the mock does not
model provider prompt caching or real embedding quality. A capped real-model probe
(`-Mode real`) is implemented but was not executed here because no provider credentials are
configured; P14 preflight (2026-12-18) confirmed `TOKENGATE_AUTOPILOT_APPROVE_REAL`,
`BENCH_SPEND_CAP_USD` and all `TOKENGATE_BENCH_*` variables absent, and the safe refusal check
exited 1 before any request. The spend ledger records `$0.00` real-provider spend with the cap
status `absent`. The probe requires an explicit environment gate (`BENCH_SPEND_CAP_USD` and the
`TOKENGATE_BENCH_*` URL, key, premium/auto and distinct judge model variables), prints a
worst-case cost projection as a dry run, requires `-Confirm` to send requests, judges each
successful response, writes a 50-item human spot-check sheet with `-Mode spot-check` agreement
analysis, and supports `-Resume`. See [Claims register](docs/CLAIMS.md) for what may be quoted.

### OpenAI compatibility

The gateway implements the Chat Completions surface and validates every request before it reaches
a provider. Anything the gateway cannot support returns an OpenAI-format error with a `param` and
`code` instead of being silently ignored.

| Surface | Behaviour |
|---|---|
| `POST /v1/chat/completions` | Non-streaming and SSE streaming, usage on the final chunk |
| Tool calls | Single and parallel `tool_calls`, streaming deltas, `finish_reason: tool_calls` |
| Structured outputs | `response_format` passthrough; the mock returns JSON for `json_object`/`json_schema` |
| `n > 1` | Supported for `1..8`; always bypasses both caches |
| Vision / image parts | Multi-part `image_url` content is passed through; cached only when all parts are text |
| `stop`, `logprobs`, `top_logprobs` | Passed through; trimming preserves them |
| `GET /v1/models` | Aliases and deployments visible to the key |
| `POST /v1/embeddings` | String or string array input, optional `dimensions`, usage included |
| Azure OpenAI | Deployment path and per-deployment `api-version` override verified by provider tests |
| Unsupported shapes | `n` outside `1..8`, token-array embeddings and malformed input fail with 400 and `unsupported_parameter` |

Tested clients:

| Client | Version | Evidence |
|---|---|---|
| OpenAI .NET SDK | 2.15.0 | `samples/openai-dotnet-client` runs non-streaming and streaming against the mock |
| OpenAI Python SDK | 3.67.0 | `samples/python-openai-client` runs non-streaming and streaming against the mock |
| Raw OpenAI HTTP contract | n/a | `CompatibilityTests` covers tool calls, JSON mode, `n`, vision, stop, logprobs and embeddings |
| Azure OpenAI HTTP | n/a | `ProviderCompatibilityTests` asserts deployment URL, `api-version` and body passthrough |

The matrix is verified in this repository with `dotnet test` and the two sample clients. It is not
a claim that every provider-specific extension is supported; unsupported parameters that are not
on this list are rejected or passed through only when the underlying provider accepts them.

### API reference

The OpenAPI document is published at `http://localhost:8080/openapi.json` and an interactive
Scalar reference is served at `http://localhost:8080/docs`. Enter a gateway key for `/v1` or an
admin/viewer key for `/admin/v1` in the bearer field. Docs pages are public; API calls still go
through the normal key checks.

`docker compose -f deploy/docker-compose.yml up --build` also runs the UI behind nginx on
`http://localhost:8081`, proxying the API on the same origin.

### Screenshots

![Overview in light theme](docs/img/dashboard-overview-light.jpg)

![Evaluations: variant comparison, bootstrap confidence intervals and worst examples](docs/img/dashboard-evaluations.jpg)

| Spend breakdown | Cache & routing |
|---|---|
| ![Spend breakdown](docs/img/dashboard-spend.jpg) | ![Cache and routing](docs/img/dashboard-cache-routing.jpg) |
| **Requests explorer** | **Budgets & alerts** |
| ![Requests explorer](docs/img/dashboard-requests.jpg) | ![Budgets and alerts](docs/img/dashboard-budgets.jpg) |
| **Tenants & teams** | **Audit log** |
| ![Tenants and teams](docs/img/dashboard-access.jpg) | ![Audit log](docs/img/dashboard-audit.jpg) |
| **Sign in** | **First-run setup** |
| ![Sign in](docs/img/dashboard-login.jpg) | ![First-run setup](docs/img/dashboard-setup.jpg) |

![Settings](docs/img/dashboard-settings.jpg)

Dark theme shares the same tokens and chart palette: see
[`docs/img/dashboard-overview-dark.jpg`](docs/img/dashboard-overview-dark.jpg).

### Demo GIF placeholder and capture instructions

No animated GIF is committed yet; the placeholder slot is `docs/img/demo.gif` (add it only when
the recording exists so the link checker never sees a missing asset). P14 preflight (2026-12-18)
found `ffmpeg` and Playwright absent and the Docker daemon unavailable, so no recording or fresh
screenshots were produced; this remains a human capture step. The 3-minute script, screenshot
map and recording tips are in [DEMO.md](docs/DEMO.md); the publication checklist is in
[PUBLICATION.md](docs/PUBLICATION.md).

To capture the GIF locally:

1. Run the API with `./scripts/dev-up.ps1`, seed with `./scripts/seed.ps1`, start the dashboard
   with `npm start` in `web/tokengate-ui`, and open `http://localhost:4200` in a 1440x900 window.
2. Record the 45-second path: sign in -> Overview (light/dark) -> Cache & routing (`tg-auto` rule)
   -> a `tg-auto` request showing `x-tg-model-used` -> Budgets (80% alert, 429 hard stop) ->
   Evaluations (A/B interval) -> benchmark caveat.
3. Export at no more than 10 MB / 15 fps, crop browser chrome and secrets, and put the file at
   `docs/img/demo.gif`. Keep the script's honest caveat: mock provider, synthetic labels, no
   production claim.

## Hardening and operations

- **Limits**: a per-key token-bucket rate limiter (`600` requests/minute, burst `120` by
  default), a 1 MB request-body ceiling, a 120 s request timeout, and a bounded telemetry queue
  that drops records instead of slowing responses. Rejections use the OpenAI error envelope and
  standard `x-ratelimit-*` / `Retry-After` headers.
- **SSRF guard**: every provider endpoint is checked against `Providers:AllowedHosts` at startup
  and on each admin routing update. Non-HTTPS is accepted only for loopback development.
- **Graceful shutdown**: in-flight requests and the metering writer get
  `Limits:ShutdownTimeoutSeconds` (30 s) to drain.
- **Containers**: the API runs as a non-root user; the dashboard runs as the unprivileged nginx
  image on port 8080. CI builds both images and scans them with Trivy, and validates the Bicep
  template.
- **Load test**: `./scripts/loadtest.ps1` publishes the API, drives a closed-loop HTTP workload
  and records throughput, p50/p95/p99 latency and the sampled working set in
  [`docs/benchmark/load-test.md`](docs/benchmark/load-test.md). The committed run is a
  single-machine loopback with the mock provider; it is an overhead check, not a capacity claim.
- **Azure demo**: `deploy/azure/main.bicep` provisions Container Apps, Azure SQL, Redis, Key
  Vault, Log Analytics and Application Insights. `./deploy/azure/deploy.ps1 -DryRun` validates the
  template without Azure credentials. See the [deployment notes](deploy/azure/README.md). A
  read-only `.github/workflows/azure-whatif.yml` workflow runs `az bicep build` and a what-if only
  when Azure repository secrets exist; it never deploys and has not been executed here. P14
  preflight found `az`, `gh` and Azure credentials absent, so no what-if run exists.
- **CI verification workflows**: `.github/workflows/verify-docker.yml` (manual dispatch + weekly)
  runs the Compose smoke test (seed, 50 requests, dashboard totals), the Redis Stack HNSW live
  test and the kind 2-replica smoke, uploading logs and markdown results as artifacts. It is
  committed but was not triggered in P13 or P14 because `gh` was unavailable and the local Docker
  daemon was not running; no run URL or artifact exists yet.
- **Multi-instance**: routing updates are persisted and every replica polls the newest version
  (`Cluster:ConfigSyncSeconds`, 5 s by default); the metering writer is idempotent per request
  ULID; Redis shares the exact cache and spend counters. The [Helm chart](deploy/helm/tokengate/README.md)
  runs 2 replicas with probes, HPA, PodDisruptionBudget and non-root security contexts, and
  `deploy/kind/smoke.ps1` documents the two-replica kind acceptance test.

### Security and privacy

Gateway keys are stored as hashes and shown once. Admin, viewer and gateway roles are separate.
Tenant id is part of every cache key and Redis prefix, provider credentials never enter the
database or logs, payload logging is per-key and redacted before storage, and budgets are
enforced server-side. The full threat model, evidence map and residual risks are in
[`docs/SECURITY.md`](docs/SECURITY.md); redaction precision, recall and gaps are in
[`docs/REDACTION.md`](docs/REDACTION.md).

### Limitations

The benchmark is a deterministic **mock** run with a simulated provider, and quality means
answer-label agreement, not judged model quality. No real-provider benchmark, real embedding
sweep, Azure what-if/deployment, live alert firing or live OIDC/Entra integration is claimed
here; SQL Server was rehearsed on LocalDB only. Local Docker/Redis Stack/kind checks are
environment-gated and recorded with explicit pass/skip reasons in the
[P12 verification record](docs/operations/2026-12-17-verification.md) and
[P14 preflight record](docs/operations/2026-12-18-p14-preflight.md); the `verify-docker`
workflow has not run yet (`gh` unavailable in P13/P14; Docker daemon unavailable in P14). The
[spend ledger](docs/operations/spend-ledger.json) records `$0.00` real-provider spend and an
absent cap. The optional Engram joint benchmark is
scaffolded and tested with the mock provider only — its report is **not** an Engram measurement.
Those gaps, the behavioural limits (per-process rate limiting, per-replica semantic cache on
plain Redis, best-effort telemetry) and non-goals are listed in
[`docs/LIMITATIONS.md`](docs/LIMITATIONS.md). Use the [Claims register](docs/CLAIMS.md) before
quoting any number externally.

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md) for build, test and pull-request rules. Keep changes
focused, add tests alongside behavior changes, and run the local gate before opening a PR:

```powershell
dotnet build TokenGate.sln
dotnet test TokenGate.sln
cd web/tokengate-ui; npm test -- --watch=false; npm run build; cd ../..
./scripts/verify-local.ps1
./scripts/ci/check-links.ps1 -Online
```

Security issues should follow [SECURITY.md](SECURITY.md), not a public issue.

## Development

```powershell
dotnet build TokenGate.sln
dotnet test TokenGate.sln
cd web/tokengate-ui; npm test
./scripts/bench.ps1               # regenerate the mock benchmark report and CSVs
./scripts/semantic-tune.ps1       # regenerate the mock semantic threshold sweep
./scripts/loadtest.ps1            # record a loopback load test
./scripts/engram-bench.ps1 -Mode validate   # validate the P11 Engram task set
./scripts/ci/engram-mock-smoke.ps1          # mock-provider Engram harness test (scaffold only)
./scripts/verify-local.ps1        # local gate incl. environment-gated Docker/Redis/kind checks
./scripts/ci/check-links.ps1 -Online
./deploy/azure/deploy.ps1 -DryRun
helm lint deploy/helm/tokengate
```

Configuration lives in `src/TokenGate.Api/appsettings.json`; secrets belong in environment
variables or a local, git-ignored file. See `docs/DECISIONS.md` for the running decision log and
`docs/REDACTION.md` for the payload-redaction corpus, measured precision/recall and known gaps.

## License

MIT. See [LICENSE](LICENSE).
