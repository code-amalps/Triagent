# P8 semantic threshold tuning

Source: `docs/benchmark/semantic-pairs.json` (written 2026-12-11).
Embedder: `deterministic` (512 dimensions, deterministic).

## Labeled set

| Metric | Value |
|---|---|
| Pairs | 240 |
| Same-answer (reusable) | 120 |
| Different-answer (must not reuse) | 120 |
| Categories | account-profile, alerts, billing-payment, documents, login-auth, order-cancel, password-reset, pricing-plan, refund, shipping, support-hours, token-budget |

## Chosen operating point

The sweep rejects reuse when the numeric guard conflicts or cosine similarity is below the threshold.
The chosen point maximizes F1 subject to a false-reuse rate of at most 5%;
if no point satisfies that constraint, it falls back to the lowest false-reuse point on the curve.

| Metric | Value |
|---|---|
| Chosen threshold | 0.93 |
| Predicted reuse | 41 |
| Precision | 100.00% |
| Recall | 34.17% |
| F1 | 50.93% |
| **False reuse rate** | **0.00%** |
| False reject rate | 65.83% |
| Accuracy | 67.08% |

At the configured threshold (0.93), the same set reports precision 100.00%, recall 34.17%, and false-reuse 0.00%. The chosen point is the configured value.

## Precision/recall curve

| Threshold | Predicted | TP | FP | FN | TN | Precision | Recall | F1 | False reuse |
|---|---|---|---|---|---|---|---|---|---|
| 0.50 | 117 | 86 | 31 | 34 | 89 | 73.50% | 71.67% | 72.57% | 26.50% |
| 0.51 | 117 | 86 | 31 | 34 | 89 | 73.50% | 71.67% | 72.57% | 26.50% |
| 0.52 | 116 | 85 | 31 | 35 | 89 | 73.28% | 70.83% | 72.03% | 26.72% |
| 0.53 | 116 | 85 | 31 | 35 | 89 | 73.28% | 70.83% | 72.03% | 26.72% |
| 0.54 | 116 | 85 | 31 | 35 | 89 | 73.28% | 70.83% | 72.03% | 26.72% |
| 0.55 | 116 | 85 | 31 | 35 | 89 | 73.28% | 70.83% | 72.03% | 26.72% |
| 0.56 | 116 | 85 | 31 | 35 | 89 | 73.28% | 70.83% | 72.03% | 26.72% |
| 0.57 | 114 | 83 | 31 | 37 | 89 | 72.81% | 69.17% | 70.94% | 27.19% |
| 0.58 | 109 | 79 | 30 | 41 | 90 | 72.48% | 65.83% | 69.00% | 27.52% |
| 0.59 | 109 | 79 | 30 | 41 | 90 | 72.48% | 65.83% | 69.00% | 27.52% |
| 0.60 | 108 | 78 | 30 | 42 | 90 | 72.22% | 65.00% | 68.42% | 27.78% |
| 0.61 | 98 | 74 | 24 | 46 | 96 | 75.51% | 61.67% | 67.89% | 24.49% |
| 0.62 | 98 | 74 | 24 | 46 | 96 | 75.51% | 61.67% | 67.89% | 24.49% |
| 0.63 | 95 | 71 | 24 | 49 | 96 | 74.74% | 59.17% | 66.05% | 25.26% |
| 0.64 | 92 | 69 | 23 | 51 | 97 | 75.00% | 57.50% | 65.09% | 25.00% |
| 0.65 | 92 | 69 | 23 | 51 | 97 | 75.00% | 57.50% | 65.09% | 25.00% |
| 0.66 | 92 | 69 | 23 | 51 | 97 | 75.00% | 57.50% | 65.09% | 25.00% |
| 0.67 | 89 | 67 | 22 | 53 | 98 | 75.28% | 55.83% | 64.11% | 24.72% |
| 0.68 | 89 | 67 | 22 | 53 | 98 | 75.28% | 55.83% | 64.11% | 24.72% |
| 0.69 | 77 | 64 | 13 | 56 | 107 | 83.12% | 53.33% | 64.97% | 16.88% |
| 0.70 | 77 | 64 | 13 | 56 | 107 | 83.12% | 53.33% | 64.97% | 16.88% |
| 0.71 | 75 | 63 | 12 | 57 | 108 | 84.00% | 52.50% | 64.62% | 16.00% |
| 0.72 | 75 | 63 | 12 | 57 | 108 | 84.00% | 52.50% | 64.62% | 16.00% |
| 0.73 | 68 | 58 | 10 | 62 | 110 | 85.29% | 48.33% | 61.70% | 14.71% |
| 0.74 | 68 | 58 | 10 | 62 | 110 | 85.29% | 48.33% | 61.70% | 14.71% |
| 0.75 | 68 | 58 | 10 | 62 | 110 | 85.29% | 48.33% | 61.70% | 14.71% |
| 0.76 | 68 | 58 | 10 | 62 | 110 | 85.29% | 48.33% | 61.70% | 14.71% |
| 0.77 | 67 | 57 | 10 | 63 | 110 | 85.07% | 47.50% | 60.96% | 14.93% |
| 0.78 | 62 | 54 | 8 | 66 | 112 | 87.10% | 45.00% | 59.34% | 12.90% |
| 0.79 | 61 | 54 | 7 | 66 | 113 | 88.52% | 45.00% | 59.67% | 11.48% |
| 0.80 | 59 | 52 | 7 | 68 | 113 | 88.14% | 43.33% | 58.10% | 11.86% |
| 0.81 | 58 | 51 | 7 | 69 | 113 | 87.93% | 42.50% | 57.30% | 12.07% |
| 0.82 | 55 | 49 | 6 | 71 | 114 | 89.09% | 40.83% | 56.00% | 10.91% |
| 0.83 | 50 | 45 | 5 | 75 | 115 | 90.00% | 37.50% | 52.94% | 10.00% |
| 0.84 | 49 | 44 | 5 | 76 | 115 | 89.80% | 36.67% | 52.07% | 10.20% |
| 0.85 | 47 | 43 | 4 | 77 | 116 | 91.49% | 35.83% | 51.50% | 8.51% |
| 0.86 | 47 | 43 | 4 | 77 | 116 | 91.49% | 35.83% | 51.50% | 8.51% |
| 0.87 | 42 | 41 | 1 | 79 | 119 | 97.62% | 34.17% | 50.62% | 2.38% |
| 0.88 | 42 | 41 | 1 | 79 | 119 | 97.62% | 34.17% | 50.62% | 2.38% |
| 0.89 | 42 | 41 | 1 | 79 | 119 | 97.62% | 34.17% | 50.62% | 2.38% |
| 0.90 | 42 | 41 | 1 | 79 | 119 | 97.62% | 34.17% | 50.62% | 2.38% |
| 0.91 | 41 | 41 | 0 | 79 | 120 | 100.00% | 34.17% | 50.93% | 0.00% |
| 0.92 | 41 | 41 | 0 | 79 | 120 | 100.00% | 34.17% | 50.93% | 0.00% |
| 0.93 ** | 41 | 41 | 0 | 79 | 120 | 100.00% | 34.17% | 50.93% | 0.00% |
| 0.94 | 36 | 36 | 0 | 84 | 120 | 100.00% | 30.00% | 46.15% | 0.00% |
| 0.95 | 36 | 36 | 0 | 84 | 120 | 100.00% | 30.00% | 46.15% | 0.00% |
| 0.96 | 36 | 36 | 0 | 84 | 120 | 100.00% | 30.00% | 46.15% | 0.00% |
| 0.97 | 36 | 36 | 0 | 84 | 120 | 100.00% | 30.00% | 46.15% | 0.00% |
| 0.98 | 35 | 35 | 0 | 85 | 120 | 100.00% | 29.17% | 45.16% | 0.00% |
| 0.99 | 35 | 35 | 0 | 85 | 120 | 100.00% | 29.17% | 45.16% | 0.00% |

## Misclassified pairs at the chosen threshold

False positives (0): none.

False negatives (79): `pwd-pos-02` (0.775), `pwd-pos-03` (0.775), `pwd-pos-05` (0.600), `pwd-pos-07` (0.425), `pwd-pos-09` (0.338), `ord-pos-06` (0.333), `ord-pos-09` (0.813), `ref-pos-02` (0.577), `ref-pos-05` (0.830), `ref-pos-06` (0.577), `ref-pos-07` (0.560), `ref-pos-08` (0.565), `ref-pos-09` (0.489), `ship-pos-01` (0.479), `ship-pos-03` (0.000), `ship-pos-04` (0.621), `ship-pos-06` (0.447), `ship-pos-07` (0.000), `ship-pos-09` (0.660), `ship-pos-10` (0.421), `price-pos-01` (0.800), `price-pos-02` (0.722), `price-pos-03` (0.796), `price-pos-05` (0.769), `price-pos-06` (0.830), `price-pos-07` (0.627), `price-pos-08` (0.793), `price-pos-09` (0.479), `price-pos-10` (0.722), `hours-pos-02` (0.688), `hours-pos-03` (0.333), `hours-pos-04` (0.481), `hours-pos-05` (0.830), `hours-pos-06` (0.481), `hours-pos-07` (0.706), `hours-pos-09` (0.813), `hours-pos-10` (0.958), `acct-pos-02` (0.600), `acct-pos-05` (0.446), `acct-pos-06` (0.460), `acct-pos-07` (0.844), `acct-pos-08` (0.591), `acct-pos-09` (0.333), `bill-pos-02` (0.333), `bill-pos-04` (0.688), `bill-pos-05` (0.577), `bill-pos-06` (0.516), `bill-pos-07` (0.000), `bill-pos-08` (0.600), `bill-pos-09` (0.577), `auth-pos-02` (0.869), `auth-pos-03` (0.342), `auth-pos-04` (0.333), `auth-pos-06` (0.446), `auth-pos-07` (0.660), `auth-pos-08` (0.621), `auth-pos-09` (0.258), `budget-pos-01` (0.869), `budget-pos-02` (0.479), `budget-pos-03` (0.418), `budget-pos-04` (0.638), `budget-pos-05` (0.688), `budget-pos-06` (0.446), `budget-pos-07` (0.492), `budget-pos-08` (0.000), `budget-pos-09` (0.838), `budget-pos-10` (0.479), `doc-pos-06` (0.479), `doc-pos-07` (0.479), `doc-pos-08` (0.722), `alert-pos-02` (0.430), `alert-pos-03` (0.460), `alert-pos-04` (0.290), `alert-pos-05` (0.722), `alert-pos-06` (0.600), `alert-pos-07` (0.830), `alert-pos-08` (0.638), `alert-pos-09` (0.775), `alert-pos-10` (0.722)

## Limitations

- The embedder is the deterministic lexical Mock. It is not a learned embedding model and these
  numbers must not be read as production semantic-cache quality. The same tool accepts a
  production embedder before a real threshold is chosen.
- The pairs are authored for this repository, not sampled from live traffic. They cover
  paraphrases, polarity flips, entity swaps and numeric changes, but the distribution is not
  the production request distribution.
- The numeric guard is part of the decision rule, so numeric false positives are rejected
  before similarity is considered. Without the guard the false-reuse rate would be higher.
- Tool calls and structured response formats are excluded from semantic reuse by default,
  so this curve does not describe those request classes.

Reproduce:

```powershell
./scripts/semantic-tune.ps1
```
