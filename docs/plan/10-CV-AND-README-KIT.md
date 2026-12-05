# 10 - CV, README and Interview Kit

## CV bullets (fill X, Y, Z only from your benchmark report)

**Project line**
> TokenGate - OpenAI-compatible LLM gateway (ASP.NET Core, Redis, Azure OpenAI, Angular) | github.com/code-amalps/TokenGate

**Bullets (pick 3-4)**
- Designed and built an LLM gateway providing exact and semantic response caching, cost-aware model routing with fallback, per-team token budgets, and spend attribution across apps, features and models.
- Reduced estimated spend by X% on a synthetic support workload (Y requests) and Z% on a mixed enterprise workload, with judged answer quality within d points (95% CI), using a reproducible benchmark harness.
- Built an evaluation pipeline (LLM-as-judge, user feedback, A/B experiments) that compares cost versus quality per model or prompt variant; semantic cache threshold tuned on a 200-pair labeled set (precision P, false-reuse rate F).
- Implemented PII redaction, tenant-isolated caching, and resilience (circuit breaker, fail-open cache) with Testcontainers-based integration tests and CI on GitHub Actions; gateway overhead p95 under N ms.
- Delivered Angular dashboard for FinOps and quality owners; deployed with Bicep to Azure Container Apps with OpenTelemetry tracing.

**Shorter version (if space is tight)**
> Built TokenGate, an LLM gateway (.NET, Redis, Angular) with semantic caching, model routing, budgets and LLM-as-judge evaluation; benchmarked X% cost reduction on a stated workload with measured quality impact.

## README outline
1. One-line pitch and badges (build, license, release)
2. Why this exists (3 sentences, the three pain points)
3. Architecture diagram (from 02) and request flow
4. Quickstart: `docker compose up`, seed, swap base URL in 3 lines of code
5. Features table with status
6. Dashboard screenshots
7. Benchmark results table (copied from report) with workload names and caveats
8. Configuration reference (routing JSON, budgets, cache settings)
9. How caching, routing and evaluation work (short)
10. Security and privacy notes
11. Limitations and roadmap (be candid; it builds trust)
12. Contributing, license (MIT)

## 3-minute demo script
- 0:00 Problem: "Three apps, one bill, no idea which feature costs what."
- 0:20 Change base URL in a sample app, send traffic.
- 0:45 Dashboard: spend by team and feature, cache hit ratio, savings.
- 1:15 Routing: show a rule sending extraction to the cheap model; show a fallback event.
- 1:45 Budget: hit 80%, alert; hit 100%, 429.
- 2:10 Evaluation: A/B comparison; point at the cost down, quality delta with CI.
- 2:40 Benchmark report one-liner and limitations.

## LinkedIn post skeleton
Hook with the honest framing: "Most GenAI demos stop at a chatbot. I built the part that runs it in production." Then problem, 3 features, one measured number with the workload named, link, and one lesson learned (e.g. semantic cache thresholds are a precision problem, not a similarity problem).

## Interview prep (answer hints)
1. **Why a gateway vs APIM AI gateway, LiteLLM, Portkey?** Build-vs-buy: learning and control vs speed; know what each offers; where yours is deliberately smaller.
2. **How do you prevent wrong semantic cache hits?** Exact match on system prompt and tools, fuzzy only on the last user turn, tuned threshold from labeled pairs, similarity logged, per-route disable, measured false-reuse rate.
3. **Does routing reduce tokens?** No, it reduces cost; same tokens to a cheaper model; quality trade-off measured by evaluation.
4. **How do you count tokens when streaming?** `stream_options.include_usage`; else tokenizer estimate flagged as estimated.
5. **How do you stay correct under concurrency for budgets?** Atomic Redis counters, DB reconciliation, documented overshoot bound.
6. **What if Redis or DB is down?** Fail open for cache; buffered async writes with drop counter; never fail the user call for telemetry.
7. **How is tenant isolation guaranteed?** Tenant in key and prefix, tests, no shared embeddings index across tenants.
8. **How did you evaluate quality without ground truth?** LLM-as-judge with rubric, different judge model, hand-checked sample for agreement, labeled gold subset.
9. **What did the benchmark not cover?** Synthetic workloads, judge bias, price changes, provider prompt caching variability.
10. **What would you do next?** Entra ID auth, multi-region, guardrail plugins, OpenTelemetry GenAI semantic conventions, per-request budget estimates.
