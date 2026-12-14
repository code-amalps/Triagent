# Degradation matrix

TokenGate prefers **serving a useful answer over failing the request**. The matrix records what
each dependency failure does to traffic, data and operators, and which knob changes the
behaviour. "Fail open" means the request continues without the dependency; "fail closed" means
the request is rejected in OpenAI error format.

## Summary

| Dependency | Failure mode | Request path | Data | Detection | Recovery |
|---|---|---|---|---|---|
| Redis (exact cache) | unavailable | **Fail open**: cache bypass, provider called | No cache entries written | `checks.cache.errors`, `/readyz` ready | Restore Redis; cache repopulates on demand |
| Redis (exact cache) | slow / timeout | **Fail open** after `Cache:TimeoutMs` | Cache misses, no corruption | hit ratio drops, latency rises | Raise timeout briefly or disable cache |
| Redis Stack (semantic) | unavailable | **Fail open**: semantic lookup skipped | No new entries | `semanticCache` counters, logs | Restore Redis Stack or disable semantic cache |
| Redis (spend counters) | unavailable | **Fail open**: budget check cannot enforce | Counters may resync from request rows | budget logs, admin budgets screen | Restore Redis; reconcile from `RequestRecords` |
| SQL Server / SQLite | unavailable | **Fail open**: response served, telemetry dropped after retry | Request rows lost for the outage | `/readyz` `database=unavailable`, writer `failed` | Restore database, watch writer drain |
| SQL Server / SQLite | slow | Response path unaffected (async writes) | Queue may fill and drop | writer `dropped`/`failed`, database latency | Fix database; reduce load |
| Provider | 429 | Retry, then fallback | Request row records the fallback | `x-tg-*` headers, logs, request rows | Provider quota or routing change |
| Provider | 5xx | Retry, then fallback | Request row records the failure | circuit opens after threshold | Provider recovers; circuit closes |
| Provider | timeout | Retry, then fallback, then `504` | Request row may be written with error | latency and error ratio | Raise `Limits:RequestTimeoutSeconds` or route elsewhere |
| All providers | down | **Fail closed** with OpenAI-format error | Error row written when the DB is up | 5xx ratio alert | Restore a provider or routing target |
| Circuit breaker | open | **Fail closed** for that deployment, fallback chain used | No row for skipped attempt | circuit state in routing view | Wait `CircuitBreakSeconds` after recovery |
| Rate limiter | saturated | **Fail closed** `429` + `Retry-After` | No row | response headers | Raise limit or add external limiter |
| Budget store | unavailable | **Fail open** (cannot prove the limit) | Spend may overshoot | budget logs | Restore store; reconcile |
| Config sync | poll fails | Last good routing stays live | Admin update still persisted | replicas differ in `routing.version` | Restore DB/network; next poll applies |
| Telemetry exporter | unreachable | **Fail open**: request unaffected | Local logs only | exporter warnings | Restore connectivity; no replay |
| SQLite disk | full / read-only | Responses continue until writes fail; then telemetry drops | Writes fail; corruption risk if the file is damaged | writer `failed`, OS logs | Free space or move to SQL Server; verify backup |
| Gateway key | revoked | **Fail closed** `401` for that key | No row | 401 rate for one key | Issue a replacement key |
| Admin key | revoked | Admin/UI **fail closed** `401/403` | No row | operators locked out | Recover via bootstrap key or DB procedure |

## Fail-open vs fail-closed

| Concern | Decision | Why |
|---|---|---|
| Exact and semantic cache | Fail open | A cache is an optimisation; a miss is always safe. |
| Metering and payload logging | Fail open (bounded queue) | Blocking a completion on telemetry would turn a database incident into an outage. |
| Budget enforcement | Fail open | Availability beats a best-effort quota; the admin report reconciles spend. |
| Authentication | Fail closed | An unauthenticated request must never reach a provider. |
| Rate limiting | Fail closed | The caller is told to retry; this protects the provider. |
| Routing config | Last good config | A malformed update must not take down all traffic. |
| Provider failure | Fail closed only after fallbacks | Return a structured error rather than an invented answer. |

## Operator checklist during degradation

1. `GET /healthz` — process alive?
2. `GET /readyz` — which dependency is down? Note the writer counters.
3. `GET /admin/v1/system/health` — database latency, cache errors, metering drops, routing version.
4. `GET /admin/v1/requests?limit=20` — error codes and provider messages.
5. Follow the matching incident playbook in [RUNBOOK.md](RUNBOOK.md).
6. After recovery, verify the writer drains (`written` increases) and compare
   `/admin/v1/usage/summary` with the provider dashboard. Rows dropped during the outage are not
   replayed automatically.

## Limits of this matrix

- Redis and provider failures are exercised with unit tests and the mock provider, not with a
  live Redis or a real provider outage.
- SQL Server is verified on LocalDB (migrate, backup, restore); an Azure SQL failover is not.
- Budget enforcement under hard concurrency can overshoot by in-flight requests; the matrix
  describes the intended behaviour, not a per-request guarantee.
