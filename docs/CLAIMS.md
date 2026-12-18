# Claims register

Every public claim about TokenGate (README, CV, LinkedIn, talks or interviews) should trace to
an entry in this register. If a claim is not listed here, treat it as unverified until evidence
is added and recorded in the [P12 verification record](operations/2026-12-17-verification.md) or
the [P13 evidence record](operations/2026-12-17-p13-autopilot.md) or the
[P14 preflight record](operations/2026-12-18-p14-preflight.md). The P14
[spend ledger](operations/spend-ledger.json) records `$0.00` real-provider spend with the cap
variable absent.

**Repository name:** `code-amalps/Triagent` (the project name is TokenGate; links use the actual
repository slug). **Release:** `v1.0.0`
([GitHub Release](https://github.com/code-amalps/Triagent/releases/tag/v1.0.0)).

## Status legend

| Status | Meaning |
|---|---|
| **Evidence-backed** | Produced by committed code/tests/reports or a recorded verification run. |
| **Mock-only** | Measured on the **deterministic mock harness, simulated provider**; never quote as a real-provider or production result. |
| **Dry-run only** | Template/script validated without the external service (Azure, live alerts, real provider). |
| **Not verified** | Implemented or documented but not executed in this environment. |

## Product and engineering claims

| ID | Claim | Evidence | Status | Allowed wording |
|---|---|---|---|---|
| C01 | OpenAI-compatible gateway: point an OpenAI SDK at TokenGate by changing base URL and key for chat completions (JSON and SSE), tools, structured outputs, vision, `n`, stop/logprobs, embeddings, `/v1/models` and Azure deployment paths | `tests/TokenGate.Api.Tests/CompatibilityTests.cs`, `tests/TokenGate.Providers.Tests/ProviderCompatibilityTests.cs`, `samples/openai-dotnet-client`, `samples/python-openai-client` | Evidence-backed | "OpenAI-compatible chat completions surface verified by tests and two sample SDK clients; unsupported parameters return structured errors." Do not claim full OpenAI API coverage. |
| C02 | Exact response cache is tenant-scoped, fail-open, has TTL and purge, and never lets a cache failure block a request | `tests/TokenGate.Cache.Tests`, `tests/TokenGate.Api.Tests/TenantIsolationTests.cs` | Evidence-backed | "Tenant-scoped exact cache with fail-open behavior and purge." |
| C03 | Semantic cache hashes system/developer prompts, history, tools, response format and deployment into a scope hash, keeps a numeric guard, and fails open | `tests/TokenGate.Cache.Tests/SemanticCacheTests.cs`, `tests/TokenGate.Core.Tests` | Evidence-backed | "Scope-hashed semantic reuse on the last user turn only, with a numeric guard and fail-open behavior." |
| C04 | Redis Stack (RediSearch HNSW) semantic index is implemented and opt-in | `src/TokenGate.Cache/RedisSemanticIndex.cs`, `tests/TokenGate.Cache.Tests/RedisSemanticIndexLiveTests.cs`, verification record | Evidence-backed (live test environment-gated) | "Opt-in Redis Stack HNSW index; see verification record for whether the live test ran on this machine." Do not claim a live Redis Stack run unless the verification record says it passed. |
| C05 | Real embedding providers are supported for the semantic cache and threshold tuner: OpenAI-compatible `/embeddings` and Azure OpenAI deployments | `src/TokenGate.Providers/OpenAiEmbedder.cs`, `tests/TokenGate.Providers.Tests/OpenAiEmbedderTests.cs`, `src/TokenGate.Benchmark` tuner, `docs/CONFIGURATION.md#embeddings`, `docs/operations/2026-12-18-p14-preflight.md` | Evidence-backed (unit tests only) | "Semantic cache and tuner can call OpenAI-compatible or Azure OpenAI embeddings; verified with unit tests using a fake HTTP handler. No real-provider embedding run is committed; P14 preflight found embedding env vars absent and the real path refused before any request." |
| C06 | Cost-aware routing: aliases, policies, experiments, fallback chains, retries and circuit breaker | `tests/TokenGate.Core.Tests`, `tests/TokenGate.Api.Tests` | Evidence-backed | "Aliases, policies, experiments, fallback chains and circuit-breaker retries verified by tests." |
| C07 | Prompt trimming: history window, duplicate-context removal, system-prompt stabilization and per-route `max_tokens` cap | `tests/TokenGate.Core.Tests`, `docs/benchmark/trimming-eval.md` | Evidence-backed | "Four independent trimming toggles verified by tests; synthetic evaluation recorded." |
| C08 | Server-side budgets: soft alerts and hard stop (`429 budget_exceeded`), pricing table, spend attribution by tenant/team/app/feature/model | `tests/TokenGate.Api.Tests`, `tests/TokenGate.Core.Tests` | Evidence-backed | "Server-side budgets with soft alerts and a hard stop, spend attribution and pricing table, covered by tests." |
| C09 | LLM-as-judge evaluation worker, user feedback and A/B comparison with bootstrap confidence intervals | `tests/TokenGate.Evaluation.Tests`, `tests/TokenGate.Api.Tests`, dashboard evaluation screen | Evidence-backed (judge logic tested; real-model judge probe not executed) | "Evaluation pipeline with LLM-as-judge scoring, feedback and A/B bootstrap intervals, tested with deterministic/mock responses. No real-model judge run was executed." |
| C10 | Security controls: hashed gateway keys with roles, audit log, SSRF host allowlist, per-key rate limits, request size ceiling, redacted payload logging | `docs/SECURITY.md`, `tests/TokenGate.Api.Tests`, `tests/TokenGate.Evaluation.Tests/RedactionCorpusTests.cs` | Evidence-backed | "Hashed keys, role separation, audit log, SSRF allowlist, rate limits and pattern-based redaction, verified by tests." Do not claim it guarantees PII removal or has had a penetration test. |
| C11 | Redaction precision/recall 100% on the 55-case corpus (30 traps, 25 sensitive cases), with a 95% test floor | `docs/REDACTION.md`, `tests/TokenGate.Evaluation.Tests/RedactionCorpusTests.cs` | Evidence-backed (corpus-specific) | "100% case-level precision and recall on a 55-case labelled corpus, with a 95% regression floor." Always name the corpus; redaction is best-effort and not a guarantee for arbitrary text. |
| C12 | Angular dashboard with overview, spend, cache/routing, requests, evaluations, budgets, access, audit and settings screens | `web/tokengate-ui`, screenshots in `docs/img/`, dashboard tests in the verification record | Evidence-backed | "Angular operator dashboard with nine screens and committed screenshots; test count is in the verification record." |
| C13 | CI runs build, tests, container image builds/scans, Bicep validation and documentation link check; release tags publish multi-arch images with SBOM/provenance and deploy docs to GitHub Pages | `.github/workflows/ci.yml`, `.github/workflows/docs.yml`, `.github/workflows/release.yml`, [release run 49258345864](https://github.com/code-amalps/Triagent/actions/runs/49258345864), <https://code-amalps.github.io/Triagent/> | Evidence-backed | "CI builds and tests on push/PR; v1.0.0 release published multi-arch API/UI images to GHCR with SBOM and provenance and deployed the docs site." |
| C14 | Deployment assets: Docker Compose, non-root API/UI images, Helm chart, Azure Bicep template, kind smoke procedure | `deploy/`, verification record, `.github/workflows/verify-docker.yml`, `.github/workflows/azure-whatif.yml`, `docs/operations/2026-12-18-p14-preflight.md` | Evidence-backed (templates validated; local Docker/kind not run here) | "Compose, Helm, Bicep and kind deployment assets are checked in; Bicep and Helm are template-validated. Local Docker/kind execution status is in the verification record; the manual/weekly verify-docker workflow has not run in P13 or P14 (no `gh`/Docker daemon), so no run URL exists." |
| C15 | Optional P11 Engram joint-benchmark scaffold: frozen task-set validation, E0/E1 protocol scripts, TokenGate request attribution/export extraction, paired outcome analysis with bootstrap 95% CIs and report generator | `bench/engram/README.md`, `bench/engram/tasks/tasks.example.json`, `scripts/engram-bench.ps1`, `scripts/ci/engram-mock-smoke.ps1`, `src/TokenGate.Benchmark/EngramBenchmark.cs`, `tests/TokenGate.Benchmark.Tests/EngramBenchmarkTests.cs`, `docs/benchmark/engram-mock.md` | Evidence-backed (mock scaffold only; no real Engram run) | "Scaffolded an Engram joint-benchmark harness and validated it end-to-end against the TokenGate mock provider only; no real Engram effect was measured." Never quote the mock scaffold report as an Engram result. |

## Benchmark and measurement claims

All benchmark numbers below are **mock-only** unless explicitly labelled real-model. Use the exact
wording "deterministic mock harness, simulated provider" when quoting them, and always name the
workload and the synthetic nature of the labels.

| ID | Claim | Evidence | Status | Allowed wording |
|---|---|---|---|---|
| B01 | W1 support FAQ (1,000 requests): all features cut cost/request by 95.0% ($0.000052 -> $0.000003), cache hit rate 79.9% | `docs/benchmark/REPORT.md` (generated 2026-12-12 by `./scripts/bench.ps1`) | Mock-only | "In the deterministic mock harness (simulated provider), W1 support FAQ cost per request fell 95.0% with a 79.9% combined cache hit rate." Never omit the mock/simulated-provider qualifier. |
| B02 | W2 RAG Q&A (600 requests): cost/request reduced 28.9% ($0.000554 -> $0.000394), 0.0% cache hit, 100.00% answer-label agreement | `docs/benchmark/REPORT.md` | Mock-only | "In the deterministic mock harness (simulated provider), W2 RAG Q&A cost per request fell 28.9% through routing alone; cache hits were 0% by design." |
| B03 | W3 mixed enterprise (1,000 requests): cost/request reduced 68.7% ($0.000191 -> $0.000060), 40.0% cache hit, 100.00% answer-label agreement | `docs/benchmark/REPORT.md` | Mock-only | "In the deterministic mock harness (simulated provider), W3 mixed enterprise cost per request fell 68.7% with a 40.0% cache hit rate." |
| B04 | Isolated levers: exact cache alone cut W1 cost 65.7% (65.7% hit rate); adding semantic reuse reached 77.0%; routing alone cut W2 28.9%; trimming alone cut W3 prompt tokens 23.8% and cost 19.3% | `docs/benchmark/REPORT.md` condition tables | Mock-only | Quote only with the mock/simulated-provider qualifier and the condition name. |
| B05 | Semantic false reuse was 0.00% on every workload; answer-label agreement was 100.00% | `docs/benchmark/REPORT.md` | Mock-only | "0.00% false reuse and 100.00% answer-label agreement on synthetic labels in the mock harness; this is a cache-correctness check, not judged answer quality." Never present answer-label agreement as LLM-judge quality. |
| B06 | Semantic threshold sweep on 240 labelled pairs (120 reusable, 120 must-not-reuse, 12 categories): threshold 0.93 gives precision 100.00%, recall 34.17%, F1 50.93%, false-reuse 0.00%, accuracy 67.08% | `docs/benchmark/semantic-tuning.md` and `.csv`, generated with the deterministic embedder | Mock-only | "On a 240-pair labelled set with the deterministic mock embedder, threshold 0.93 gave 100.00% precision, 34.17% recall and 0.00% false reuse; recall is low and the result is not a production embedding model." |
| B07 | Trimming on the synthetic six-scenario corpus: history window alone removed 53.8% of prompt tokens, all policies together 56.1%, with structural retention in 6/6 scenarios | `docs/benchmark/trimming-eval.md` | Mock-only (synthetic corpus, deterministic token estimate) | "On a synthetic six-scenario corpus with the gateway's deterministic token estimate, the history window removed 53.8% of prompt tokens and all policies 56.1%, with structural retention in 6/6 scenarios. Structural retention is not an answer-quality claim." |
| B08 | P1 gateway overhead: p50 1.02 ms, p95 3.45 ms streaming TTFB overhead over 30 samples in the test host | `docs/benchmark/p1-overhead.md`, `OverheadProbeTests` | Evidence-backed (in-process, mock provider) | "In-process test-host streaming TTFB overhead with the mock provider: p50 1.02 ms, p95 3.45 ms (30 samples); excludes network and provider time." |
| B09 | P10 load test: 30,882 requests over 15.014 s, 0 errors, 2,056.94 req/s, p50 9.79 ms, p95 23.276 ms, p99 41.917 ms, peak working set 211.1 MB | `docs/benchmark/load-test.md` (recorded 2026-12-12) | Evidence-backed (single-machine loopback, mock provider, rate limiting disabled) | "Single-machine loopback load test with the mock provider: ~2,057 req/s, 0 errors, p95 23.3 ms over ~30.9k requests; not a production capacity claim." |
| B10 | Real-model benchmark and real threshold sweep tooling: env-gated, worst-case cost projection dry run, `-Confirm` execution, judge scoring, 50-item spot-check sheet with agreement analysis, resume | `src/TokenGate.Benchmark/RealBenchmark.cs`, `tests/TokenGate.Benchmark.Tests/RealBenchmarkTests.cs`, `scripts/bench.ps1`, `scripts/semantic-tune.ps1`, verification records `docs/operations/2026-12-17-verification.md` and `docs/operations/2026-12-18-p14-preflight.md` | Evidence-backed (dry run + unit tests) | "The real-model probe and tuner are implemented with a spend cap, env gate, dry-run projection, confirmation, judge, spot-check and resume, verified by tests and a dry run. No real-provider run was executed here; P14 preflight found the approval flag, cap and provider variables absent and the safe refusal exited 1 before any request. The P14 spend ledger is `$0.00` with cap status absent." |

## Deployment and operations claims

| ID | Claim | Evidence | Status | Allowed wording |
|---|---|---|---|---|
| D01 | Azure Bicep template provisions Container Apps, Azure SQL, Redis, Key Vault, Log Analytics and Application Insights, with four scheduled-query alerts | `deploy/azure/main.bicep`, `deploy/azure/deploy.ps1 -DryRun`, Bicep validation in CI, `.github/workflows/azure-whatif.yml` | Dry-run only | "Bicep template compiles and validates in dry-run; the four alert rules are defined and a read-only what-if workflow is checked in but not yet executed. No Azure subscription deployment or live alert firing was executed." |
| D02 | Helm chart deploys 2 API replicas, HPA, PodDisruptionBudget, probes, non-root security contexts and optional Redis | `deploy/helm/tokengate`, `helm lint`/`helm template` validation recorded in P10b/P10c docs | Dry-run only (template-validated) | "Helm chart is lint/template validated for 2 replicas with probes, HPA, PDB and non-root contexts; kind smoke is environment-gated and its status is in the verification record." |
| D03 | SQL Server migrations, backup and restore were rehearsed with SQL Server 2025 LocalDB | `docs/operations/2026-12-14-p10c-rehearsal.md` | Evidence-backed (LocalDB only) | "SQLite and SQL Server migration/backup/restore were rehearsed locally (SQL Server LocalDB); Azure SQL is not verified." |
| D04 | SLOs and alerts are operating targets defined as four scheduled-query alerts, not measured production results | `docs/SLO.md`, `deploy/azure/main.bicep` | Dry-run only | "SLOs are documented operating targets; alert templates compile but no alert has fired against live telemetry." |
| D05 | OIDC/Entra ID is deferred; bootstrap and database keys are the current auth path | `docs/LIMITATIONS.md`, `docs/SECURITY.md` | Not verified (not implemented) | "Authentication uses hashed gateway/admin/viewer keys; Entra ID/OIDC is on the roadmap, not implemented." |
| D06 | Manual/weekly CI workflows for Docker compose smoke, Redis Stack HNSW live test and kind 2-replica smoke (`verify-docker`), plus a read-only Azure Bicep what-if gated on repository secrets (`azure-whatif`), are committed | `.github/workflows/verify-docker.yml`, `.github/workflows/azure-whatif.yml`, `scripts/ci/compose-smoke.ps1`, P13 evidence record, P14 preflight record | Implemented; execution not verified | "The verify-docker and azure-whatif workflows are checked in; they have not been executed yet because `gh`/Docker and Azure credentials were unavailable in P13 and P14. No run URL or artifact exists." Do not claim either workflow passed. |

## Claims that must not be made

- No production cost-reduction percentage, production throughput, or real-model quality score.
- No real-provider benchmark result, real embedding threshold sweep result, or judged model-quality
  claim; the committed reports are mock-only.
- No claim that Redis Stack HNSW, Docker image builds or kind smoke passed unless a recorded
  local or CI verification result shows a pass; the P12 record has explicit skips and the P13/P14
  `verify-docker` workflow execution was blocked.
- No claim that the `verify-docker` or `azure-whatif` workflows passed, that the Azure what-if
  ran, or that any Azure deployment occurred.
- No real Engram / P11 benchmark result; the committed Engram report is a mock/scaffold harness
  test only and must not be quoted as an Engram effect. No real embedding sweep or real-model
  benchmark result was produced in P13 or P14.
- No claim that CI was confirmed green for the P14 final commit: `gh` was unavailable in P14, so
  only the local gate is recorded. No real-provider spend was incurred (`$0.00` ledger; cap
  variable absent).
- No claim that Azure was deployed, alerts fired, OIDC/Entra works, or SQL Server ran on Azure SQL.
- No claim that redaction removes all PII or that the project had a security audit.
- No claim that the repository uses the old TokenGate slug (only the `tokengate-api`
  and `tokengate-ui` package names keep that word); the repository is `code-amalps/Triagent`.
