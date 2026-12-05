# 01 - Product Requirements and Scope

## Problem
Teams with several GenAI features in production face three issues: unattributed spend, repeated expensive calls, and no way to tell whether quality changed after a prompt or model change.

## Product
A drop-in proxy. Apps change only their base URL and API key. TokenGate then provides:
1. Response caching (exact first, semantic later)
2. Cost-aware model routing with fallback
3. Token and cost tracking per tenant, team, app, feature, model
4. Budgets and alerts
5. Prompt/response logging with PII redaction
6. Automated quality evaluation (LLM-as-judge, user feedback) and experiment comparison
7. A dashboard that shows the cost versus quality trade-off

## Personas
- **App developer**: wants one endpoint, one key, no code changes beyond base URL.
- **Platform/FinOps owner**: wants spend by team, budgets, alerts, savings report.
- **ML/quality owner**: wants to compare model or prompt variants on cost and judged quality.

## Goals
- OpenAI-compatible `/v1/chat/completions` (streaming and non-streaming)
- Measured, reproducible savings with a published benchmark
- Runs locally with one command (`docker compose up`)
- Clean .NET + Angular codebase suitable for a CV

## Non-goals (keep scope honest)
- Not a full multi-provider SDK; support Azure OpenAI, OpenAI-compatible endpoints, and Mock
- No fine-tuning, no prompt management UI, no RBAC beyond admin vs tenant keys
- No billing/invoicing
- No guarantee of savings: results depend on workload

## MVP (must ship)
P0-P6: proxy, Mock + Azure OpenAI/OpenAI-compatible providers, usage and cost tracking, exact cache, routing with fallback, budgets, Angular dashboard.

## Phase 2 (should ship for the CV story)
P7-P9: logging with redaction, evaluation worker, semantic cache, prompt trimming, benchmark harness and report.

## Phase 3 (polish)
P10: deployment to Azure Container Apps (Bicep), docs, demo, CV kit. Optional P11: Engram joint benchmark.

## Success criteria
- `docker compose up` gives a working gateway, Redis, DB and dashboard
- Existing OpenAI SDK sample app works by changing base URL only
- Benchmark report with baseline vs each feature: tokens, cost, latency, quality, with confidence intervals
- 80%+ line coverage on core libraries, CI green
- README with architecture diagram, quickstart, benchmark table, limitations
