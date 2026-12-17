# P9 benchmark report

Generated 2026-12-12 04:38 UTC by `./scripts/bench.ps1`.
This is the **mock run**: it measures gateway mechanics (caching, routing, trimming, cost math)
on synthetic workloads. It does not measure model quality; the labels only detect whether a
cache hit replayed an answer that belongs to a different request.

## Summary

- **W1 support FAQ**: all features together cut cost per request by 95.0% ($0.000052 -> $0.000003), with 79.9% cache hit rate and 100.00% answer-label agreement.
- **W2 RAG Q&A**: all features together cut cost per request by 28.9% ($0.000554 -> $0.000394), with 0.0% cache hit rate and 100.00% answer-label agreement.
- **W3 mixed enterprise**: all features together cut cost per request by 68.7% ($0.000191 -> $0.000060), with 40.0% cache hit rate and 100.00% answer-label agreement.

The reduction is a mock-workload result at the prices below. It is not a claim about a
production model or provider bill.

## Setup

| Item | Value |
|---|---|
| Runtime | .NET 10.0.12 |
| Operating system | Microsoft Windows 10.0.26300 |
| Seeds | 101, 202, 303 |
| Conditions | C0 passthrough, C1 exact, C2 semantic, C3 routing, C4 trimming, C5 all |
| Premium deployment | `mock-large` at $0.6000 in / $2.4000 out per 1M tokens |
| Cheap deployment | `mock-small` at $0.1500 in / $0.6000 out per 1M tokens |
| Semantic threshold | 0.95 (deterministic embedder) |
| Provider latency | Excluded (0 ms simulated provider). Latency columns are harness pipeline time only. |
| Prices | The mock price table in `src/TokenGate.Api/appsettings.json`; replace it before a real run. |

## Workloads

| Workload | Shape |
|---|---|
| W1 support FAQ | 1,000 requests over 120 Zipf-weighted intents, 5–10 paraphrases per intent |
| W2 RAG Q&A | 600 unique questions over 96 document chunks, 3–6 chunks per prompt, 10% duplicated chunk |
| W3 mixed enterprise | 1,000 requests: 40% extraction, 40% chat history, 20% reasoning-heavy |

Correct-answer labels are synthetic. In W1 all paraphrases of one intent share a label, so
reuse across paraphrases counts as correct. W2 and the reasoning slice use unique labels, so
any cross-request semantic reuse there is a false reuse.

## W1 support FAQ

| Condition | Billed tokens/req | Cost/req (95% CI) | Total cost | Exact hit | Semantic hit | False reuse | Quality | p95 pipeline |
|---|---|---|---|---|---|---|---|---|
| C0 passthrough | 42 | $0.000052 ($0.000052–$0.000052) | $0.1558 | 0.0% | 0.0% | 0.00% | 100.00% | 0.057 ms |
| C1 exact cache | 14 | $0.000018 ($0.000017–$0.000019) | $0.0535 | 65.7% | 0.0% | 0.00% | 100.00% | 0.225 ms |
| C2 semantic cache | 10 | $0.000012 ($0.000011–$0.000013) | $0.0358 | 37.0% | 40.1% | 0.00% | 100.00% | 15.371 ms |
| C3 routing | 42 | $0.000013 ($0.000013–$0.000013) | $0.0390 | 0.0% | 0.0% | 0.00% | 100.00% | 0.072 ms |
| C4 trimming | 42 | $0.000052 ($0.000052–$0.000052) | $0.1558 | 0.0% | 0.0% | 0.00% | 100.00% | 0.100 ms |
| C5 all on | 8 | $0.000003 ($0.000002–$0.000003) | $0.007828 | 27.2% | 52.8% | 0.00% | 100.00% | 1.938 ms |

Isolated levers: C1, C2, C3 and C4 are each compared with C0; C5 combines them.

## W2 RAG Q&A

| Condition | Billed tokens/req | Cost/req (95% CI) | Total cost | Exact hit | Semantic hit | False reuse | Quality | p95 pipeline |
|---|---|---|---|---|---|---|---|---|
| C0 passthrough | 879 | $0.000554 ($0.000549–$0.000560) | $0.9976 | 0.0% | 0.0% | 0.00% | 100.00% | 0.603 ms |
| C1 exact cache | 879 | $0.000554 ($0.000549–$0.000560) | $0.9976 | 0.0% | 0.0% | 0.00% | 100.00% | 1.187 ms |
| C2 semantic cache | 879 | $0.000554 ($0.000549–$0.000560) | $0.9976 | 0.0% | 0.0% | 0.00% | 100.00% | 5.623 ms |
| C3 routing | 879 | $0.000394 ($0.000383–$0.000407) | $0.7095 | 0.0% | 0.0% | 0.00% | 100.00% | 0.834 ms |
| C4 trimming | 879 | $0.000554 ($0.000549–$0.000560) | $0.9976 | 0.0% | 0.0% | 0.00% | 100.00% | 1.580 ms |
| C5 all on | 879 | $0.000394 ($0.000383–$0.000407) | $0.7095 | 0.0% | 0.0% | 0.00% | 100.00% | 6.845 ms |

Isolated levers: C1, C2, C3 and C4 are each compared with C0; C5 combines them.

## W3 mixed enterprise

| Condition | Billed tokens/req | Cost/req (95% CI) | Total cost | Exact hit | Semantic hit | False reuse | Quality | p95 pipeline |
|---|---|---|---|---|---|---|---|---|
| C0 passthrough | 273 | $0.000191 ($0.000186–$0.000195) | $0.5716 | 0.0% | 0.0% | 0.00% | 100.00% | 0.170 ms |
| C1 exact cache | 237 | $0.000159 ($0.000153–$0.000164) | $0.4758 | 40.0% | 0.0% | 0.00% | 100.00% | 0.328 ms |
| C2 semantic cache | 237 | $0.000159 ($0.000153–$0.000164) | $0.4758 | 40.0% | 0.0% | 0.00% | 100.00% | 1.080 ms |
| C3 routing | 273 | $0.000076 ($0.000074–$0.000078) | $0.2279 | 0.0% | 0.0% | 0.00% | 100.00% | 0.240 ms |
| C4 trimming | 211 | $0.000154 ($0.000151–$0.000157) | $0.4613 | 0.0% | 0.0% | 0.00% | 100.00% | 0.269 ms |
| C5 all on | 182 | $0.000060 ($0.000057–$0.000062) | $0.1790 | 40.0% | 0.0% | 0.00% | 100.00% | 1.350 ms |

Isolated levers: C1, C2, C3 and C4 are each compared with C0; C5 combines them.

![Cost per request by condition](charts/cost-per-request.svg)

![Cache hit rate by condition](charts/cache-hit-rate.svg)

![Pipeline latency by condition](charts/pipeline-latency.svg)

## Quality and false reuse

The mock provider embeds a request-specific answer label in every response. The runner checks
that the label on the served response matches the label on the current request. A semantic hit
with a different label is counted as false reuse. This is a cache-correctness check, not an
LLM-as-judge score: the mock cannot tell a good answer from a bad one.

## Gateway overhead

The latency columns above are the in-process time for resolve, trim, cache lookup and the
simulated provider call. They are not a network or provider benchmark. The separate P1
measurement in `docs/benchmark/p1-overhead.md` records streaming time-to-first-byte overhead
through the test host.

## Semantic cache tuning

The chosen threshold comes from the labeled pair set in `docs/benchmark/semantic-tuning.md`.
Those numbers use the same deterministic embedder and are not a production embedding model.

## Limitations and threats to validity

- Synthetic workloads authored for this repository; they are not sampled from customer traffic.
- The provider is deterministic and simulated. Cost changes come from tokens and cache hits,
  not from a real provider's prompt-cache or quality behaviour.
- Quality is answer-label agreement, not judged answer quality. A real run is required for a
  quality claim.
- Prices are the mock table in appsettings. Real prices change and must be recorded at run time.
- The semantic embedder is lexical; a production embedder changes both hit rate and false reuse.

## Real-model run

`./scripts/bench.ps1 -Mode real` replays a capped subset against a running gateway using
configured deployments and a distinct judge deployment. It is gated by environment variables
(`BENCH_SPEND_CAP_USD`, `TOKENGATE_BENCH_BASE_URL`, `TOKENGATE_BENCH_API_KEY`,
`TOKENGATE_BENCH_PREMIUM_MODEL`, `TOKENGATE_BENCH_AUTO_MODEL`,
`TOKENGATE_BENCH_JUDGE_MODEL`), prints a worst-case cost projection, and requires `-Confirm`
before any request is sent. It writes `docs/benchmark/real-run.csv`, `real-run.md`,
`real-spot-check.csv` (up to 50 sampled answers) and `real-observations.jsonl`; `-Resume` skips
completed rows. No real run was executed in this environment because no provider credentials
are configured.

## Reproduce

```powershell
./scripts/bench.ps1
./scripts/bench.ps1 -Mode real -MaxCost 0.50 -PerWorkload 25
./scripts/bench.ps1 -Mode real -MaxCost 0.50 -PerWorkload 25 -Confirm
./scripts/bench.ps1 -Mode spot-check
```
