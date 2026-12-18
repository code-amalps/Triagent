# Engram joint benchmark report

> **Mock/scaffold run.** This validates the Engram joint-benchmark harness with the
> TokenGate mock provider and simulated agent outcomes. It is **not** a measurement of
> Engram's effect on a real coding agent and must not be quoted as one.

- Run label: mock provider scaffold (simulated agent outcomes; not Engram)
- Generated at (UTC): 2026-12-18T03:35:30Z
- Task set: 12 tasks on `code-amalps/Triagent` at `567cae66017911b247097d1a2c7e443b65b05737`
- TokenGate request rows read: 24
- Outcome rows: 24
- Matched E0/E1 pairs: 12
- Unattributed request rows: 0
- Missing-counterpart outcomes: 0

## Aggregate

| Metric | E0 | E1 | E1 vs E0 |
|---|---|---|---|
| Success rate | 100.0% | 100.0% | 0.0 pp |
| Billed prompt tokens | 614 | 473 | 23.0% reduction |
| Cached prompt tokens | 0 | 0 | |
| Completion tokens | 449 | 449 | |
| Cost USD | 0.000362 | 0.000340 | 5.9% reduction |
| Calls | 12 | 12 | |

| Paired measure (n = 12) | Mean | Median | 95% CI |
|---|---|---|---|
| Billed input-token reduction | 23.2% | 22.8% | 21.9% to 24.7% |
| Cost reduction | 5.9% | 5.9% | 5.6% to 6.2% |

The confidence intervals are percentile bootstrap intervals over matched task/attempt
pairs. With few pairs they are necessarily wide; report them as measured.

## Per task

| Task | Category | Success E0 / E1 | Billed input tokens E0 / E1 | Cached input E0 / E1 | Cost USD E0 / E1 | Calls E0 / E1 | Wall s E0 / E1 |
|---|---|---|---|---|---|---|---|
| t01 | explain-code | 1/1 (100%) / 1/1 (100%) | 58 / 46 | 0 / 0 | 0.000034 / 0.000032 | 1 / 1 | 0.474 / 0.067 |
| t02 | bug-fix | 1/1 (100%) / 1/1 (100%) | 50 / 38 | 0 / 0 | 0.000030 / 0.000029 | 1 / 1 | 0.046 / 0.035 |
| t03 | feature | 1/1 (100%) / 1/1 (100%) | 54 / 42 | 0 / 0 | 0.000031 / 0.000029 | 1 / 1 | 0.045 / 0.036 |
| t04 | refactor | 1/1 (100%) / 1/1 (100%) | 47 / 36 | 0 / 0 | 0.000027 / 0.000026 | 1 / 1 | 0.049 / 0.050 |
| t05 | explain-code | 1/1 (100%) / 1/1 (100%) | 54 / 42 | 0 / 0 | 0.000031 / 0.000029 | 1 / 1 | 0.101 / 0.057 |
| t06 | feature | 1/1 (100%) / 1/1 (100%) | 50 / 38 | 0 / 0 | 0.000030 / 0.000028 | 1 / 1 | 0.066 / 0.102 |
| t07 | bug-fix | 1/1 (100%) / 1/1 (100%) | 52 / 41 | 0 / 0 | 0.000030 / 0.000028 | 1 / 1 | 0.211 / 0.063 |
| t08 | refactor | 1/1 (100%) / 1/1 (100%) | 41 / 29 | 0 / 0 | 0.000026 / 0.000024 | 1 / 1 | 0.064 / 0.067 |
| t09 | explain-code | 1/1 (100%) / 1/1 (100%) | 56 / 45 | 0 / 0 | 0.000034 / 0.000032 | 1 / 1 | 0.050 / 0.052 |
| t10 | feature | 1/1 (100%) / 1/1 (100%) | 49 / 37 | 0 / 0 | 0.000031 / 0.000029 | 1 / 1 | 0.056 / 0.048 |
| t11 | bug-fix | 1/1 (100%) / 1/1 (100%) | 54 / 42 | 0 / 0 | 0.000028 / 0.000026 | 1 / 1 | 0.094 / 0.058 |
| t12 | refactor | 1/1 (100%) / 1/1 (100%) | 49 / 37 | 0 / 0 | 0.000030 / 0.000028 | 1 / 1 | 0.049 / 0.035 |

## Claim wording template

This mock/scaffold report cannot fill the claim template. Only a real recorded run may use:

> On N coding tasks in repo R using agent A and model M, enabling Engram changed billed input tokens by X% (95% CI a-b) with task success S1 vs S2.

Keep the measured CI and both success rates in the same sentence.
