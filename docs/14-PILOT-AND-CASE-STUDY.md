# 14 — Pilot Plan and Case Study

A small pilot with real feedback is worth more than a polished demo with invented success claims. Simulation is fine if it is labelled honestly.

## 1. Pilot plan (after M5, ideally before M7)

| Item | Plan |
|---|---|
| Participants | 1–3 people who do support, BA, or operations work (colleagues, friends, community). Use only **synthetic** tickets — never real customer data, never employer data. |
| Setup | Fresh clone → `dev.ps1 up` on their machine, or a hosted demo if available. Measure time-to-first-run (G10). |
| Tasks | (1) Run 5 provided tickets; (2) approve one refund and reject one; (3) find in the audit log why a ticket was escalated; (4) change a threshold in Settings. |
| Observe | Where do they hesitate? Do they trust the timeline? Is the approval context sufficient? Any confusing terminology? |
| Collect | Task success (Y/N), time per task, confidence 1–5 ("I would let this handle tickets with approvals on"), top 3 problems, one thing they liked. |
| Output | `docs/pilot/PILOT_REPORT.md`: participants (anonymised), tasks, raw scores, problems, changes made. Report small-n honestly ("n=2, qualitative"). |

Feedback form template: task-by-task success + time, the confidence score, free text, and a consent line allowing anonymised quotes.

## 2. Case study outline (`docs/case-study.md`, M7-S08)

1. Customer problem (simulated) and constraints
2. Discovery: conflicts and decisions (from `02`)
3. Architecture and the three decisions that mattered most (ADR-0003, 0004, 0002)
4. Safety design: what the agent cannot do and how that is tested (G2, G3, G5)
5. Reliability: idempotency and crash recovery evidence (G8)
6. Evaluation: method, dataset limits, results (**real-model numbers only if produced**; otherwise say not yet measured)
7. What I would do differently / known limitations
8. Pilot findings (if any)

## 3. CV rules for this project

- Use only statements backed by `evidence/` or a report.
- Prefer measured numbers (e.g., "0 unsafe actions in N adversarial cases", "p95 X ms at 50 users on <hardware>") over adjectives.
- Label simulated parts as simulated.
- Do not list technologies that were not actually used in the final repo.
