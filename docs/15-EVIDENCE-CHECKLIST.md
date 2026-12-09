# 15 — Customer Engagement Evidence Checklist

Maps the "FDE evidence package" to repo artefacts. Status values as in `09` §6. Update in `STATUS.md` (this file lists where evidence lives, not progress).

| # | Evidence | Where it lives | Produced in |
|---|---|---|---|
| 1 | Customer problem statement and discovery notes | `docs/02-DISCOVERY-NOTES.md` (simulated) | pre-built |
| 2 | Requirements and assumptions | `docs/01-AGENTIC-BRD.md` | pre-built |
| 3 | Solution architecture diagram | `docs/03-ARCHITECTURE.md` (+ final in README) | pre-built / M7-S07 |
| 4 | Architecture decision records | `docs/adr/` | pre-built, extended throughout |
| 5 | API contracts and integration documentation | `docs/05-API-CONTRACT.md`, `docs/openapi/triagent.v1.json`, `docs/12-LLM-GATEWAY-INTEGRATION.md` | M1-S08, M2 |
| 6 | Working application with realistic demo data | `docs/10-DEMO-DATA-SPEC.md`, seeders, `evals/datasets/` | M1-S09, M6-S01 |
| 7 | Automated unit and integration tests | `tests/` | all milestones |
| 8 | Security and failure-mode test report | `evidence/G2,G3,G5,G8,G9/` + summary `docs/security-report.md` | M4, M5, M7-S04 |
| 9 | Performance benchmark report | `evidence/G7/` | M7-S02 |
| 10 | Deployment guide and operational runbook | `docs/11-DEPLOYMENT-AND-RUNBOOK.md`, `deploy/azure/README.md` | M0, M7-S05/06 |
| 11 | Customer handover and training guide | `docs/handover/CUSTOMER_HANDOVER_GUIDE.md` | M7-S06 |
| 12 | Before-and-after business impact analysis (assumptions explicit) | `docs/impact/BUSINESS_IMPACT_ANALYSIS.md` | M7-S06 |

Real pilot feedback (optional but strongest): `docs/pilot/PILOT_REPORT.md` (`14`).
