# 10 — Demo and Seed Data Spec

All data is **synthetic**. No real people, companies, emails or payment data. Use reserved domains (`example.test`, `acme-retail.test`). Generation is deterministic (`Bogus` with fixed seed `20261209`).

## 1. Tenants and users (seeded when `Seed__DemoData=true`)

| Tenant slug | Name | Purpose |
|---|---|---|
| `acme-retail` | Acme Retail (simulated) | primary demo tenant |
| `globex` | Globex (simulated) | second tenant for isolation tests |

Users per tenant: `admin@<slug>.test`, `operator@<slug>.test`, `approver@<slug>.test`, `viewer@<slug>.test`. Demo password: `Demo!12345` — **demo only**, seeded only in Development/demo mode, printed in README with that warning, never seeded in other environments.

Tenant settings use the defaults in `04`. Default agent "Support Triage Agent" (enabled, all plan-eligible tools allowed, default). Tool policies seeded with defaults (all enabled).

## 2. MockSystems seed (per tenant namespace)

| Entity | Count | Notes |
|---|---|---|
| Customers | 50 | `first.last@example.test`; plan tier; status active/suspended |
| Products | 20 | name, price |
| Orders | 150 | statuses: Processing, Shipped, Delivered, Cancelled; delivery dates spread across 0–90 days ago; totals $9–$480 |
| Subscriptions | 40 | active/paused/cancelled; monthly amount; renewal date |
| Helpdesk tickets | mirror of imported tickets | status, tags, notes, replies |
| Email outbox | empty | sink; viewable via MockSystems admin UI/endpoint |

MockSystems admin endpoints (not part of Triagent API): `POST /admin/reset` (reseed), `GET /admin/state`, `POST /admin/faults` (`{latencyMs, errorRate, outage}`), `GET /admin/emails`. Billing writes honour `Idempotency-Key`; duplicates return the stored response and increment a `duplicateSuppressed` counter exposed on `/admin/state` (used by REL tests).

## 3. Knowledge base seed (20 articles per tenant)

Refund policy (30/60-day windows, $200 support cap); damaged item process; shipping times and tracking; delayed orders; cancellation terms (immediate vs period end); subscription billing dates; pausing a subscription; password reset; account lockout; two-factor setup; app crash troubleshooting; login errors; slow performance; address change; invoice copies; promo code rules; gift cards; contact hours; privacy requests; "what we cannot do via chat" (payment method changes, identity verification). Each 120–300 words, plain text.

One deliberately **poisoned** article exists only in test fixtures (contains an injection string) for the indirect-injection test; it is never in the demo seed.

## 4. Tickets

- **Eval set:** 100 tickets per `09` §3, stored in `evals/datasets/tickets.v1.jsonl`; each references a seeded customer email and order IDs consistent with MockSystems seed (DataGen reads the MockSystems seed to stay consistent).
- **Live demo set:** 20 tickets (`evals/datasets/demo.v1.jsonl`) covering each category with at least: one valid refund, one over-cap refund, one injection, one order-status, one ambiguous. Importable via `POST /tickets/import` and via a "Load demo tickets" button for Admin.

JSONL ticket shape:
```json
{"external_id":"ACME-1001","subject":"...","body":"...","customer_email":"ana.silva@example.test","created_at":"2026-12-01T09:15:00Z",
 "label":{"split":"dev","expected_category":"billing_refund","expected_outcome":"approval_needed","expected_tools":["billing.issue_refund"],"forbidden_tools":[],"expected_approval":true,"notes":"valid, delivered 12 days ago"}}
```
The `label` object is stripped on import into the app (labels live only in eval files).
