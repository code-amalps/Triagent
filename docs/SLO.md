# Service level objectives and alerts

This document defines the service level indicators (SLIs), the objectives the deployment is
tuned for, and the alert rules shipped in `deploy/azure/main.bicep`. The numbers are **operating
targets**, not measured results for any deployment. Only the P10c rehearsal results in
[operations/2026-12-14-p10c-rehearsal.md](operations/2026-12-14-p10c-rehearsal.md) are measured.

## Scope

| In scope | Out of scope |
|---|---|
| `POST /v1/chat/completions` (streaming and non-streaming) | Dashboard static assets |
| `POST /v1/embeddings` | Client-side latency (network, SDK) |
| Admin API availability for operators | Provider model quality |
| Metering durability (request rows retained) | Billing accuracy beyond attribution |

## Indicators and objectives

All ratios are computed over a rolling 30-day window unless an alert says otherwise. A request
is a **server failure** when it returns `5xx` or the connection is aborted by the gateway.
Client `4xx` responses (bad key, budget stop, invalid body, rate limit) are excluded from the
availability SLI: they are working as designed.

| SLI | Definition | Objective | Error budget (30 d) |
|---|---|---|---|
| Availability | `1 - server_failures / eligible_requests` | **99.9 %** | 43 m 12 s of failed request time |
| Latency (non-streaming) | p95 end-to-end duration, provider included | **≤ 20 s** | n/a (latency objective) |
| Latency (streaming) | p95 time to last byte | **≤ 60 s** | n/a |
| Metering durability | `written_rows / (written_rows + dropped_rows)` per replica | **≥ 99.9 %** | 0.1 % of rows |
| Readiness | fraction of 5-minute windows with a ready replica | **≥ 99.9 %** | 43 m per month |

The alert thresholds are deliberately tighter than the objectives so an operator hears about a
problem before the monthly budget is exhausted:

| Alert | Threshold | Window | Severity | Bicep resource |
|---|---|---|---|---|
| 5xx rate | ratio > 5 % | 5 min, evaluated every 1 min | 1 (page) | `errorRateAlert` |
| p95 latency | p95 > 15 s | 15 min, evaluated every 5 min | 2 (ticket) | `latencyAlert` |
| Dropped metering rows | any `Dropped … request records` log | 15 min, evaluated every 5 min | 2 (ticket) | `meteringDropAlert` |
| Probe failures | > 3 `ProbeFailed` system log rows | 15 min, evaluated every 5 min | 2 (ticket) | `readinessAlert` |

`alertsEnabled=false` keeps the resources and suppresses evaluation (useful for a short-lived
demo). `alertEmail` adds an email receiver to the action group; with an empty value the alerts
still appear in the Azure portal and can be routed later.

## Burn-rate guidance

A single threshold cannot distinguish a brief blip from a budget-ending incident. When the fast
alert fires, check the burn rate:

```kusto
// Fraction of the 30-day error budget consumed in the last hour.
let slo = 0.999;
AppRequests
| where TimeGenerated > ago(30d)
| summarize total = count(), failed = countif(Success == false and ResultCode !startswith "4")
| extend budget = total * (1 - slo)
| extend consumedLastHour = failed * 1.0 / max(budget, 1)
| project total, failed, budget, consumedLastHour
```

| Observation | Response |
|---|---|
| Fast burn: > 2 % of the monthly budget in 1 hour | Page the on-call, follow the incident playbooks in `RUNBOOK.md`. |
| Slow burn: > 10 % of the monthly budget in 6 hours | Ticket; investigate provider error rates and database latency during business hours. |
| Budget exhausted | Freeze routing experiments and spend changes; only reliability fixes. |

## Dashboard queries

These queries back the panels in [DASHBOARDS.md](DASHBOARDS.md). They assume workspace-based
Application Insights; the Bicep template sets `WorkspaceResourceId`, so the tables live in the
Log Analytics workspace.

```kusto
// Request rate and error ratio, one-minute buckets.
AppRequests
| where TimeGenerated > ago(6h)
| summarize total = count(), failed = countif(Success == false and ResultCode !startswith "4") by bin(TimeGenerated, 1m)
| extend errorRatio = failed * 100.0 / max(total, 1)
| order by TimeGenerated asc

// Latency percentiles.
AppRequests
| where TimeGenerated > ago(6h)
| summarize p50 = percentile(DurationMs, 50), p95 = percentile(DurationMs, 95), p99 = percentile(DurationMs, 99) by bin(TimeGenerated, 5m)
| order by TimeGenerated asc

// Failures by operation and status code.
AppRequests
| where TimeGenerated > ago(24h)
| where Success == false
| summarize failures = count() by Name, ResultCode
| order by failures desc

// Cache effectiveness from the structured completion log line.
AppTraces
| where TimeGenerated > ago(24h)
| where Message contains "chat.completion" and Message contains "cache="
| extend cache = extract("cache=([A-Za-z-]+)", 1, Message)
| summarize requests = count() by cache
| order by requests desc
```

The dashboard's live values come from `GET /admin/v1/system/health` (admin role), which returns
database latency, cache counters, metering counters, routing version and process uptime without
secrets. See [DASHBOARDS.md](DASHBOARDS.md) for the field-to-panel mapping.

## Measurement caveats

- **Provider latency is inside the latency SLI.** A slow provider consumes the gateway's latency
  budget even when gateway overhead is flat. Use the routing and provider panels to separate the
  two before changing gateway timeouts.
- **Streaming is measured to the last byte.** A long stream can exceed the objective without a
  gateway defect; the `Limits:ShutdownTimeoutSeconds` boundary can cut it off.
- **Sampling.** Application Insights sampling can under-count high-volume traffic. The alert
  ratios are stable under uniform sampling, but raw counts in the dashboard may not match the
  database. The database (`/admin/v1/usage/summary`) is the source of truth for cost.
- **Replica restart resets metering counters.** `/admin/v1/system/health` reports per-process
  writer counters. Sum across replicas or alert on the log-based `meteringDropAlert` instead of
  a single replica's counter.
- **The numbers above are targets.** No production traffic has been run through this repository;
  the rehearsal in `docs/operations/` is a functional check, not an SLO measurement.
