# Architecture Decision Records

| ID | Title |
|---|---|
| [0001](ADR-0001-modular-monolith-worker.md) | Modular monolith with a separate worker host |
| [0002](ADR-0002-postgres-job-queue.md) | Postgres-backed job queue; no RabbitMQ or Redis in v1 |
| [0003](ADR-0003-bounded-plan-agent.md) | Bounded-plan agent instead of a free-form tool loop |
| [0004](ADR-0004-tool-registry-policy-approvals.md) | Code-defined tool registry, policy engine, approvals bound to args hash |
| [0005](ADR-0005-llm-provider-abstraction.md) | LLM provider abstraction; OpenAI-compatible; mock by default; gateway via configuration |
| [0006](ADR-0006-multi-tenancy.md) | Multi-tenancy via shared schema, tenant_id and EF global filters |
| [0007](ADR-0007-authentication.md) | Authentication: local dev JWT issuer, OIDC-ready |
| [0008](ADR-0008-kb-retrieval-fts.md) | Knowledge retrieval with PostgreSQL full-text search |
| [0009](ADR-0009-evaluation-strategy.md) | Evaluation strategy: mock for pipeline regression, real model for quality, frozen split |
| [0010](ADR-0010-deployment-targets.md) | Deployment: Docker Compose locally; Azure Container Apps via Bicep |
| [0011](ADR-0011-signalr.md) | Realtime updates with SignalR |
| [0012](ADR-0012-licensing.md) | Licensing: MIT project license; permissive dependencies only |

New decisions: copy the structure of an existing ADR, take the next number, add a row here. Never edit an accepted ADR's decision silently — add a new ADR that supersedes it and mark the old one `Superseded by ADR-xxxx`.

Index check: every linked ADR file in this table exists. Last checked 2026-12-09.
