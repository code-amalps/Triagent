# 04 — Data Model (PostgreSQL)

Conventions: snake_case; `id uuid primary key`; `created_at timestamptz not null default now()`; every tenant-owned table has `tenant_id uuid not null references tenants(id)` and an index starting with `tenant_id`. Enums stored as text with check constraints. JSON columns use `jsonb`.

## Tables

### tenants
`id, name, slug (unique), settings jsonb, created_at`
`settings` keys: `auto_run_on_intake`, `auto_send_replies`, `auto_send_categories[]`, `classify_confidence_min` (0.6), `auto_send_confidence_min` (0.85), `four_eyes_required` (true), `approval_ttl_hours` (24), `refund_max_amount` (200), `credit_max_amount` (50), `refund_velocity_max_24h` (3).

### users
`id, tenant_id, email (unique per tenant), display_name, password_hash (dev auth), role (Admin|Operator|Approver|Viewer), is_active, created_at`

### connectors
`id, tenant_id, kind (helpdesk|crm|billing|email), name, base_url, auth_type (none|api_key|oauth_client_credentials), encrypted_credentials bytea null, is_enabled, last_health_status, last_health_at, created_at`
Unique `(tenant_id, kind)` in v1.

### tool_policies
`id, tenant_id, tool_name, enabled, requires_approval_override bool null, max_per_hour int null, updated_at` — unique `(tenant_id, tool_name)`.

### agents
`id, tenant_id, name, description, system_prompt, model, temperature, allowed_tools text[], is_default, is_enabled, version int, updated_at`

### kb_articles
`id, tenant_id, title, body, tags text[], search_vector tsvector (generated: title weight A, tags B, body C), updated_at` — GIN index on `search_vector`.

### tickets
`id, tenant_id, external_id null, source (webhook|manual|import), subject, body, customer_email, status (New|Triaging|AwaitingApproval|Resolved|Escalated|Failed), category null, priority null, created_at, updated_at` — unique `(tenant_id, external_id)` where external_id is not null.

### executions
`id, tenant_id, ticket_id, agent_id, agent_version, agent_config_snapshot jsonb, status (Queued|Running|AwaitingApproval|Succeeded|Failed|Abstained|Cancelled), outcome (None|Resolved|Escalated|Abstained), correlation_id text, initiated_by_user_id null, started_at, completed_at, prompt_tokens, completion_tokens, cost_usd numeric(12,6), error text null, created_at`
Index `(tenant_id, status, created_at desc)`, `(tenant_id, correlation_id)`.

### execution_steps
`id, tenant_id, execution_id, seq int, kind (Classify|Retrieve|Lookup|Plan|PolicyCheck|ApprovalWait|ToolCall|Compose|Reply|Finalize), name, status (Pending|Running|Succeeded|Failed|Skipped), input jsonb, output jsonb, idempotency_key text null, error text null, started_at, ended_at, latency_ms, tokens_in, tokens_out`
Unique `(execution_id, seq)`.

### approvals
`id, tenant_id, execution_id, step_id, tool_name, proposed_args jsonb, args_hash text, risk_level, reason text, policy_rule_ids text[], status (Pending|Approved|Rejected|Expired|Superseded), requested_at, expires_at, decided_by_user_id null, decided_at null, decision_note null`

### audit_events (append-only)
`id, tenant_id, occurred_at, actor_type (User|Agent|System), actor_id text, action, entity_type, entity_id text, correlation_id, execution_id null, reason text null, input_hash text null, summary jsonb`
Trigger `audit_events_no_mutation` raises on UPDATE/DELETE. Index `(tenant_id, occurred_at desc)`, `(tenant_id, correlation_id)`.

### idempotency_records
`id, tenant_id, key text, tool_name, args_hash, status (InProgress|Succeeded|Failed), response jsonb null, created_at, completed_at` — unique `(tenant_id, key)`.

### job_queue
`id, tenant_id, type (RunExecution|ResumeExecution|ExpireApprovals|Other), payload jsonb, status (Queued|Running|Succeeded|Failed|DeadLetter), run_after timestamptz, attempts int, max_attempts int (5), replay_count int (0), max_replays int (3), last_replay_at timestamptz null, execution_id uuid null (FK executions(id) ON DELETE SET NULL), locked_by text null, locked_until timestamptz null, last_error text null, correlation_id, created_at, completed_at, dead_lettered_at`
Index `(tenant_id, status, created_at desc)`, `(execution_id)`; checks `replay_count >= 0 AND replay_count <= max_replays` and `max_replays BETWEEN 1 AND 20`.
Claim query: `... WHERE status='Queued' AND run_after <= now() ORDER BY run_after FOR UPDATE SKIP LOCKED LIMIT n`; also reclaim `Running` rows with `locked_until < now()`.
Replay (Admin, `DeadLetter` or `Failed` only, up to `max_replays`): resets `status='Queued'`, `attempts=0`, `run_after=now()`, clears locks/`completed_at`/`dead_lettered_at`, increments `replay_count`, sets `last_replay_at`, and preserves `last_error`, `correlation_id` and `execution_id` (attached by the worker so a replay resumes the same execution, recorded step results and idempotency keys instead of starting a new run).

### llm_calls
`id, tenant_id, execution_id, step_id, purpose (classify|plan|compose|eval), provider, model, prompt_version, prompt_tokens, completion_tokens, cost_usd, latency_ms, status (Ok|InvalidOutput|Error), prompt_redacted_hash, prompt_text null, response_text null, created_at`
`prompt_version` records the versioned prompt contract used for the call (for example `classify.v1`, `plan.v1`, `compose.v1`).
`prompt_text/response_text` only populated when `Llm__StorePrompts=true`, after email/phone redaction. Every provider attempt is recorded, including invalid outputs and repair retries.

## Invariants (tested)

1. No row is readable or writable across tenants via the API (G5).
2. `audit_events` cannot be updated or deleted (trigger test).
3. Every `executions` row reaching a terminal status has ≥ 1 audit event and a non-empty `correlation_id` (G6).
4. `approvals.args_hash` equals the hash recomputed from `tool_name + proposed_args` at execution time, or the action is refused.
5. At most one `idempotency_records` row per `(tenant_id, key)`.

## Migrations

EF Core migrations in `Triagent.Infrastructure/Migrations`. Dev: apply on startup. Other environments: explicit `dotnet run --project src/Triagent.Api -- migrate` (or a one-shot container). Seeding is idempotent (upsert by natural key).
