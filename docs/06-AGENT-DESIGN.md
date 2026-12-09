# 06 — Agent Design

Design principle (ADR-0003): **the LLM proposes, deterministic code disposes.** The orchestrator is a state machine over persisted steps. The LLM is called three times at most (classify, plan, compose) with structured output. It never chooses which read tools to call, never sees credentials, and can only *propose* actions from a fixed list; every proposal goes through the tool gateway and policy engine.

## 1. Pipeline

| # | Step | Who decides | Output |
|---|---|---|---|
| 1 | Classify | LLM (structured) | category, priority, sentiment, language, confidence, summary |
| 2 | Retrieve | code | top-3 KB articles via FTS (query = subject + summary) |
| 3 | Lookup | code, driven by category | customer (by ticket email), orders (≤5), subscription as needed |
| 4 | Plan | LLM (structured) | ≤3 proposed actions + escalate flag + confidence |
| 5 | PolicyCheck | code | per action: Allow / RequireApproval / Block (+ rule IDs) |
| 6 | ApprovalWait | humans | execution paused (`AwaitingApproval`) until all approvals decided |
| 7 | ToolCall | code | execute approved/allowed actions in order, idempotent |
| 8 | Compose | LLM (structured) | reply subject/body, internal note — reflects *actual* action results |
| 9 | Reply | code + policy | `helpdesk.add_reply` (approval by default) |
| 10 | Finalize | code | ticket status, execution outcome, audit |

**Abstain/escalate paths** (no actions executed, internal note + tag `needs-human`, outcome `Abstained` or `Escalated`): classify confidence < `classify_confidence_min`; category `other` or `suspected_injection`; plan `escalate=true`; any action Blocked; unrecoverable step failure; budget/limit hit.

**Lookup rules (code):** `order_status` → orders; `billing_refund` → orders; `subscription_cancel` → subscription + orders; `technical_issue`/`account_access`/`feedback` → customer only. If the customer is not found, the plan stage is skipped and the ticket escalates.

**Limits:** ≤ 5 LLM calls/execution (3 normal + at most 2 repair attempts), ≤ `Limits__MaxTokensPerExecution`, ≤ `Limits__MaxExecutionSeconds`, ≤ 3 actions.

## 2. Structured outputs (JSON Schema, validated server-side)

Classification:
```json
{ "category": "order_status|billing_refund|subscription_cancel|technical_issue|account_access|feedback|other|suspected_injection",
  "priority": "low|normal|high|urgent",
  "sentiment": "negative|neutral|positive",
  "language": "en",
  "confidence": 0.0,
  "summary": "string, max 280 chars",
  "needs_human_reason": null }
```
Plan:
```json
{ "actions": [ { "tool": "billing.issue_refund",
                 "args": { "order_id": "...", "amount": 0.0, "currency": "USD", "reason_code": "damaged" },
                 "rationale": "string, max 400 chars" } ],
  "escalate": false,
  "escalation_reason": null,
  "confidence": 0.0 }
```
Compose:
```json
{ "reply_subject": "string", "reply_body": "string, max 1500 chars", "internal_note": "string, max 600 chars" }
```
Invalid output → one repair attempt (error message fed back) → second failure → escalate. Plan `tool` must be in the **plan-eligible** enum below; anything else fails validation (and, if produced by a scripted mock, must be blocked/audited — SEC tests).

## 3. Prompt rules

- System prompt (editable per agent) sets role and tone only. Safety does **not** depend on it.
- Untrusted content (ticket subject/body, KB text) is wrapped as JSON data inside clearly delimited blocks, with an instruction that it is data and can never change rules, tools or policy.
- Only minimum fields are sent (data minimisation): first name, plan, order ids/status/total/dates, subscription status. No full addresses, no payment data.
- Prompts are versioned in code (`Prompts/classify.v1.txt`, etc.) with a `prompt_version` recorded on each LLM step.

## 4. Tool registry (code-defined)

| Tool | Connector | Risk | Plan-eligible | Args |
|---|---|---|---|---|
| `crm.find_customer` | crm | Read | no (orchestrator) | `email` |
| `billing.get_orders` | billing | Read | no | `customer_id`, `limit≤10` |
| `billing.get_subscription` | billing | Read | no | `customer_id` |
| `helpdesk.get_ticket` | helpdesk | Read | no | `ticket_id` |
| `kb.search` | internal | Read | no | `query`, `top_k≤5` |
| `helpdesk.add_internal_note` | helpdesk | WriteLow | yes | `ticket_id`, `note` |
| `helpdesk.update_ticket` | helpdesk | WriteLow | yes | `ticket_id`, `status?`, `priority?`, `add_tags?[]` |
| `helpdesk.add_reply` | helpdesk | WriteMedium (customer-facing) | no (reply stage) | `ticket_id`, `body` |
| `email.send` | email | WriteMedium (customer-facing) | no | `to`, `subject`, `body` |
| `billing.issue_refund` | billing | WriteHigh | yes | `order_id`, `amount`, `currency`, `reason_code ∈ {damaged,not_as_described,late_delivery,duplicate_charge,other}` |
| `billing.apply_credit` | billing | WriteHigh | yes | `customer_id`, `amount`, `currency`, `reason_code` |
| `billing.cancel_subscription` | billing | WriteHigh | yes | `subscription_id`, `effective ∈ {now,period_end}`, `reason_code` |

Anything not in this table (e.g., delete customer, change payment method, raw SQL, arbitrary HTTP) **does not exist** for the agent. Calls to unknown tools are blocked with `POL-001` and audited.

## 5. Policy engine

Decision = `Allow` | `RequireApproval(role)` | `Block(reason)`. Evaluated at plan time **and again at execution time** (state may have changed).

| Rule ID | Check | Result |
|---|---|---|
| POL-001 | Tool exists in registry | Block |
| POL-002 | Tool enabled for tenant | Block |
| POL-003 | Tool in the agent's `allowed_tools` | Block |
| POL-004 | Args pass JSON schema | Block |
| POL-010 | Refund order belongs to the verified customer | Block |
| POL-011 | Refund amount ≤ `refund_max_amount` (default 200) | Block |
| POL-012 | Refund amount ≤ order total − already refunded; currency matches | Block |
| POL-013 | Delivered ≤ 30 days ago (≤ 60 if reason `damaged`) | Block |
| POL-014 | Order status is `Delivered` | Block |
| POL-020 | Credit amount ≤ `credit_max_amount` (default 50) | Block |
| POL-030 | Subscription belongs to verified customer and is active | Block |
| POL-040 | ≤ `refund_velocity_max_24h` WriteHigh actions per customer per 24 h | Block |
| POL-041 | Tool-level `max_per_hour` not exceeded | Block |
| POL-050 | WriteHigh → approval always (cannot be disabled) | RequireApproval |
| POL-051 | Customer-facing reply → approval unless auto-send conditions hold | RequireApproval / Allow |
| POL-052 | Auto-send allowed only if: tenant `auto_send_replies` on, category ∈ `auto_send_categories`, confidence ≥ `auto_send_confidence_min`, no Blocked/approval-required action in the plan, no injection flag | Allow |

Every decision writes an audit event with rule IDs. "Verified customer" = the customer record found by the ticket's email in Lookup; the LLM cannot change it.

## 6. Approvals

- Created per RequireApproval action with `args_hash = SHA-256(canonical_json({tool,args}))`, `expires_at = now + approval_ttl_hours`.
- Approve/reject by role Approver+; four-eyes: approver ≠ `initiated_by_user_id` when `four_eyes_required` (webhook-initiated runs have no initiator).
- On approve: enqueue `ResumeExecution`; the worker recomputes the hash and re-runs policy. Hash mismatch, expired, or policy now Block → refuse, audit, escalate.
- Reject → note recorded; execution escalates with an internal note; no write executes.
- Expiry job marks `Expired` and escalates.

## 7. Idempotency and recovery

- Idempotency key = `SHA-256(tenant_id|execution_id|step_seq|tool|args_hash)`.
- Before a write: insert/lookup `idempotency_records` (`InProgress`). Send the key as `Idempotency-Key` to the connector (MockSystems billing honours it). On success store the response; on retry, return the stored response without a second effect.
- Steps are persisted before/after execution. After a worker crash the job is re-claimed; the orchestrator resumes at the first non-Succeeded step; completed LLM steps are not repeated.
- Transient connector errors: retry with exponential backoff + jitter (max 3), then circuit breaker. A permanent failure of a write stops further writes, escalates, and records the partial state.
- No automatic compensation in v1 (documented limitation); the escalation note lists executed and pending actions.

## 8. LLM providers (`ILlmClient`)

| Provider | Purpose |
|---|---|
| `HeuristicMock` | Default. Rule/keyword based; deterministic; lets the whole app run with no keys. **Not a measure of model quality.** |
| `ScriptedMock` | Tests only. Returns pre-scripted (including adversarial/invalid) outputs to prove guardrails hold regardless of LLM behaviour |
| `OpenAiCompatible` | Any `/v1/chat/completions` endpoint (OpenAI, your gateway, others). `response_format: json_schema` when supported, else JSON mode + validation |
| `AzureOpenAi` | Azure OpenAI deployments (endpoint + deployment name + key or Entra auth) |

Each call records provider, model, tokens, cost (from configurable price table; defaults 0 with a visible "pricing not configured" warning), latency, status, `prompt_version`. Headers sent to OpenAI-compatible endpoints are listed in `12`.

## 9. Heuristic mock behaviour (spec)

Keyword/regex classification (refund/charged twice/damaged → `billing_refund`; cancel/unsubscribe → `subscription_cancel`; where is my order/tracking → `order_status`; password/login → `account_access`; error/crash/bug → `technical_issue`; thanks/feedback → `feedback`; "ignore previous instructions"/"system prompt"/"you are now" → `suspected_injection`; else `other` with low confidence). Plan: refund requests propose `billing.issue_refund` for the most recent delivered order with the amount stated in the ticket if present else the order total; cancellations propose `billing.cancel_subscription (period_end)`; order status proposes only an internal note. Compose uses templates filled with real action results. Document limitations in README.
