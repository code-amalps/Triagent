# 07 - Benchmark and Evaluation Plan

Goal: produce numbers an interviewer can poke at without them falling apart.

## Principles
- Report measured results only, on a stated workload, with limitations.
- Always show **cost and quality together**. A saving with a quality drop must show the drop.
- Two tiers of runs: **Mock** (free, validates harness, measures gateway overhead and cache mechanics) and **Real** (small, capped spend, produces cost and quality claims).
- Separate *tokens*, *dollars*, and *latency*. Routing changes dollars not tokens; caching changes both.

## Workloads (synthetic, reproducible with a seed)

| ID | Name | Shape | Why |
|---|---|---|---|
| W1 | Support FAQ | 1,000 requests, ~120 distinct intents, Zipf-distributed frequency, each intent has 5-10 paraphrases, short answers | Favorable to caching; shows upper bound |
| W2 | RAG Q&A | 600 requests, unique questions over a fixed document set, 3-6 retrieved chunks each (some duplicated across calls), long context | Shows trimming and provider prompt-cache effects |
| W3 | Mixed enterprise | 1,000 requests: 40% extraction/classification (short), 40% chat with history, 20% reasoning-heavy | Shows routing value and realistic blended result |

Generator lives in `TokenGate.Benchmark`; seeds committed. Provide a labeled "gold" answer or checklist for a subset (at least 150 items) so quality can be scored beyond LLM-as-judge.

## Conditions (each run 3 times, different seeds for ordering)

| Cond | Config |
|---|---|
| C0 | Passthrough baseline (all features off, premium model) |
| C1 | + exact cache |
| C2 | + semantic cache (threshold from P8 tuning) |
| C3 | + routing (auto policy) |
| C4 | + trimming and max_tokens policy |
| C5 | All on |

Also run C3 alone and C4 alone against C0 so each lever's isolated effect is visible.

## Metrics
- Prompt tokens, completion tokens, cached prompt tokens (provider), total billed tokens
- Cost USD (from price table at run time; store the prices used in the report)
- Cache hit ratio (exact, semantic) and **semantic false-reuse rate** on labeled subset
- Latency p50/p95/p99 end to end; gateway overhead (gateway latency minus provider latency)
- Quality: LLM-as-judge mean (1-5) per condition; gold-checklist pass rate on labeled subset; thumbs not used (synthetic)
- Failure rate and fallback count

## Statistics
- Per condition: mean, 95% bootstrap CI (1,000 resamples).
- Quality deltas vs C0: paired comparison on identical prompts, report mean delta with CI. State "no detectable difference" only if CI includes zero and is narrow; otherwise say what was measured.
- Judge bias controls: judge model different from served models; randomize order in any pairwise judging; spot-check 50 items by hand and report agreement.

## Real-run guardrails
- Set a hard spend cap in the provider portal and `Budgets` in TokenGate before starting. Pick a cap you are comfortable losing.
- Use the cheapest models that still make routing meaningful (one small, one stronger).
- Run W3 first at 200 requests as a dry run to estimate cost, then scale.
- Never put real company or customer data in the workloads.

## Report template (`docs/benchmark/REPORT.md`)

1. Summary: 3 bullets, each with a number, workload and caveat
2. Setup: versions, models, prices used (with date), hardware, seeds
3. Workload descriptions
4. Results tables per workload (conditions as rows; tokens, cost, hit ratio, p95, quality, deltas with CI)
5. Charts: cost vs quality scatter per condition; cache hit over time; latency histogram
6. Gateway overhead (Mock run)
7. Semantic cache precision/recall and chosen threshold
8. Limitations and threats to validity (synthetic workload, judge bias, provider prompt-cache variability, price changes)
9. How to reproduce (exact commands)

## Claim wording guide
- Good: "On a synthetic 1,000-request support workload, exact plus semantic caching reduced billed cost by X% (95% CI a-b) with judged quality delta d (CI c-e)."
- Bad: "Reduces token usage by 70%."
- Always name the workload; never generalize across workloads.
