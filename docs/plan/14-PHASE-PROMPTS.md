# Phase Prompts (resume or run one phase at a time)

Use these when a session ends, when you prefer smaller steps, or when the agent drifts. Each assumes the plan pack is in `docs/plan/`.

**Common preamble (prepend to every phase prompt):**
> You are continuing the TokenGate build. Re-read `docs/plan/02-ARCHITECTURE.md`, `03-TECH-STACK-AND-REPO.md`, and the section for this phase in `docs/plan/06-BUILD-PLAN.md`. Check `git log` and the tracker to see what exists. Follow the operating rules in `docs/plan/13-MASTER-BUILD-PROMPT.md`. Do not ask questions; log assumptions in `docs/DECISIONS.md`.

---

## P0
> Implement P0 Foundations. Create the solution and projects, Directory.Build.props, CI workflows, docker-compose (Redis Stack, optional SQL Server profile), PowerShell dev scripts, `/healthz`. Finish only when build and tests pass locally and the CI workflow files are valid. Tag p0-done and tick the tracker.

## P1
> Implement P1 Core proxy. Typed chat models, IProvider, MockProvider (latency, token counts, error injection, streaming), OpenAICompat and AzureOpenAI providers, API key auth, POST /v1/chat/completions (stream and non-stream), GET /v1/models, OpenAI-format errors, sample client using the official OpenAI SDK with base URL swapped. Add contract tests with recorded fixtures and measure gateway overhead against Mock. Tag p1-done.

## P2
> Implement P2 Usage, pricing, persistence. EF Core with SQLite default and SQL Server option, migrations, effective-dated pricing, usage extraction (including streaming include_usage and tokenizer fallback flagged as estimated), channel-based async writer, admin usage endpoints, keys CRUD, seed script. Unit-test cost math with hand-computed cases and test DB-outage behavior. Tag p2-done.

## P3
> Implement P3 Exact cache. ICacheStore with Memory and Redis implementations, canonical tenant-scoped key builder, eligibility rules, TTL, bypass/refresh headers, streaming replay, savings fields on records, cache stats and purge endpoints. Prove tenant isolation, fail-open on Redis loss, and key stability with property tests. Tag p3-done.

## P4
> Implement P4 Routing, fallback, resilience. Routing config model with validation, hot reload and versioning, aliases, policies and rules, Polly timeout/retry/circuit breaker, fallback chain, experiment splitting with sticky hashing, route reason headers, routing admin endpoints. Use Mock error injection and fake time in tests. Tag p4-done.

## P5
> Implement P5 Budgets and alerts. Budget model, atomic spend counters with DB reconciliation and month rollover, soft alerts and hard 429 budget_exceeded, alert sinks (console, webhook), admin endpoints. Add the concurrency test and document the overshoot bound. Tag p5-done.

## P6
> Implement P6 Angular dashboard in `web/tokengate-ui`. Standalone components with signals, typed API client from OpenAPI, the six pages in the plan, charts via ng2-charts, light/dark theme, responsive, nginx container and compose service. Seed Mock traffic so every page shows real data. Add component tests and save screenshots to `docs/img/`. Tag p6-done and release v0.1.0.

## P6b
> Implement P6b per `docs/plan/15-NAME-AND-FULL-RELEASE-ADDENDUM.md`: dashboard login (admin-key first, OIDC/Entra ID option), admin and viewer roles, tenant/team CRUD UI, key management UI with one-time reveal, admin audit log table and page, first-run setup wizard. Test that unauthenticated and viewer access is blocked and that every mutation is audited. Tag p6b-done and release v0.1.0.

## P7
> Implement P7 Logging, redaction, evaluation. IRedactor with a 50+ case test corpus (including false-positive traps) and documented precision/recall, per-key payload logging with retention job, EvalWorker with versioned judge rubric and strict JSON handling, feedback endpoint, /evals/compare with bootstrap CIs, Evaluations page in the dashboard. Judge calls flagged Internal and excluded from savings. Tag p7-done.

## P7b
> Implement P7b: CSV/JSON export honoring filters and redaction, OpenAPI document at /openapi.json with an interactive reference page for public and admin APIs. Test that export totals equal dashboard totals. Tag p7b-done.

## P8
> Implement P8 Semantic cache, trimming, token policies. IEmbedder (provider and deterministic Mock), ISemanticIndex (Redis Stack HNSW with in-memory fallback), eligibility and per-route thresholds, similarity logging, trimming policies with toggles, provider prompt-cache accounting, and the offline threshold-tuning tool with a labeled set of at least 200 pairs. Report precision/recall and false-reuse rate honestly. Tag p8-done.

## P8b
> Implement P8b: tests and fixes for tool calls (stream and non-stream), JSON mode/structured outputs, n>1, image content parts, /v1/embeddings, Azure api-version handling, stop, logprobs. Publish a compatibility matrix in the README with tested SDK versions; unsupported features must return a clear OpenAI-format error. Tag p8b-done.

## P9
> Implement P9 Benchmark harness and report. Build TokenGate.Benchmark: seeded workload generators W1-W3, condition runner C0-C5 with 3 repetitions, metrics collection from recorded requests, bootstrap CIs, paired quality deltas, CSV output, markdown report generator, charts. `scripts/bench.ps1` reproduces the Mock run end to end. Script the real-model run but only execute it if provider env vars are set and a spend cap is configured. Tag p9-done.

## P10
> Implement P10 Hardening, deployment, docs. Rate limiting, size limits, graceful shutdown, load test with results documented, optimized Dockerfiles, image scanning in CI, Bicep for Azure Container Apps, Azure SQL, Redis, Key Vault, App Insights (validate with az bicep build), final README per `10-CV-AND-README-KIT.md`, configuration reference, runbook, limitations, security checklist ticked. Tag v1.0.0.

## P10b
> Implement P10b: multi-instance correctness (config propagation, idempotent writer inserts by request ULID), Helm chart with probes, limits, HPA, PDB, non-root context, and a documented kind/minikube 2-replica smoke test. Tag p10b-done.

## P10c
> Implement P10c: SLOs and alert rules, gateway health dashboards, migration job strategy with rollback notes, backup/restore runbook, provider key rotation procedure, config export/import, degradation matrix. Execute the runbook once and record results. Tag p10c-done.

## P10d
> Implement P10d: SemVer policy, CHANGELOG, automated GitHub Releases, GHCR images with SBOM and provenance, version in /healthz and dashboard footer, upgrade guide, CONTRIBUTING, CODE_OF_CONDUCT, SECURITY, issue/PR templates, ROADMAP, docs site on GitHub Pages. Tagging v1.0.0 must produce release notes, images and docs automatically.

## P11 (optional)
> Implement P11 per `docs/plan/11-ENGRAM-INTEGRATION.md`: task set, run protocol scripts, TokenGate queries to extract billed tokens per condition, report generator. Do not modify Engram.

## Recovery prompts

**Agent drifted:**
> Stop. Re-read `docs/plan/13-MASTER-BUILD-PROMPT.md` operating rules and the current phase in `06-BUILD-PLAN.md`. List what you changed that is outside this phase, revert or move it, then continue.

**Tests red and unclear:**
> Do not change tests yet. Reproduce the failure, find the root cause, explain it in two sentences, then fix the code. Only change a test if the test itself is wrong, and say why.

**Review pass before tagging:**
> Review the diff for this phase against its acceptance criteria one by one, mark each pass or fail with evidence (test name or command output), fix failures, then tag.
