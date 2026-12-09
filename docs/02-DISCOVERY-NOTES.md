# 02 — Discovery Notes (SIMULATED)

> **This is a simulated customer engagement** written to practise forward-deployed-engineering discovery. Names and facts are fictional. Do not present it as a real client. Replace or supplement it with real pilot feedback when available (`14-PILOT-AND-CASE-STUDY.md`).

## Customer snapshot — Acme Retail

Mid-size online retailer. ~500 support tickets/day, 14 support staff in two time zones. Systems: a helpdesk, a CRM, a billing/orders platform, and email. Azure tenant exists. IT will accept one new managed database (PostgreSQL) but no new vendors.

## Stakeholders

| Name (fictional) | Role | Priority |
|---|---|---|
| Maya Fernandes | VP Customer Support | Faster first response; fewer repetitive tickets |
| Daniel Okoro | Support Ops Lead | Predictable workflow; easy to tune; no black box |
| Ren Tanaka | Finance Controller | No money moves without a named human approver |
| Sofia Marin | IT Security | Tenant/data isolation, audit trail, secrets handling |

## Discovery meeting 1 — what we heard

1. Maya: "I want most tickets resolved with no human touching them." Ren (separate call): "No refund leaves the building without a person approving it."
2. Daniel: operators lose time on lookups (customer → orders → subscription → policy). Drafting replies is the second biggest time sink.
3. Sofia: tickets contain personal data. She wants to know exactly what goes to the AI provider and wants every action traceable. Preference for EU data residency (not a firm requirement).
4. Typical volume mix (customer estimate, unverified): order status ~30%, refunds ~20%, subscription changes ~12%, technical issues ~15%, account access ~8%, other ~15%.
5. Refund policy today: within 30 days of delivery; damaged items within 60 days; manual cap of $200 for support staff, above that goes to a manager.

## Conflicts and how we resolved them (decisions)

| Conflict | Decision | Where recorded |
|---|---|---|
| "Full automation" vs "no unsupervised refunds" | Automate read/triage/draft; **all** money actions require approval; customer replies need approval by default, with an opt-in auto-send for low-risk categories | FR-031, FR-033 |
| "What goes to the AI?" | Data minimisation: only the fields needed for the task are sent; no payment details exist in scope; prompts are not stored by default in production profile | `07` T-11 |
| Data residency | Assumption: deploy in an EU Azure region; provider choice is configuration. Not verified with the customer | `OPEN_QUESTIONS.md` |
| Unknown ticket mix | Eval set is built to cover all categories plus adversarial cases; real mix measured during pilot | `10` |

## Constraints

- Budget: single developer; delivery in milestone increments, each runnable.
- Timeline target: first demo after M3, pilot-ready after M5, release after M7.
- Integration: all systems exposed via REST; real vendors replaced by a bundled mock-systems service.
- Compliance: no certification claims are made.

## Open discovery questions (carry into `OPEN_QUESTIONS.md`)

1. What is the real ticket category distribution? (Pilot)
2. Which customer replies, if any, may be sent without review? (Default: none)
3. Is EU residency mandatory? (Assumed preferred)
4. Who owns tool-policy changes — Support Ops or IT? (Assumed: Admin role)

## Success measures agreed (simulated)

Median first-response time, operator handling time, % tickets needing no human touch, refund error rate, and audit completeness. Baselines are **assumptions** documented in the business impact analysis (M7-S06) and must be labelled as such.
