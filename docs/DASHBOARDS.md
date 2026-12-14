# Gateway health dashboards

Two dashboards cover the same signals at different depths:

1. **Live gateway health** in the Angular dashboard, fed by `GET /admin/v1/system/health`.
   It answers "is the gateway healthy right now, on this replica?" and needs no Azure access.
2. **Azure Monitor / Application Insights** panels from the KQL in `docs/SLO.md`. They answer
   "is the fleet healthy over time, and is the error budget burning?"

The JSON below is the response shape the live panels read. It is produced by
`AdminEndpoints.GetSystemHealthAsync` and covered by `RuntimeAdminTests`.

## Live health response

```json
{
  "status": "ready",
  "service": "TokenGate",
  "version": "1.0.0",
  "environment": "Production",
  "replica": "tokengate-api-abc123",
  "startedAt": "2026-12-14T10:00:00+00:00",
  "uptimeSeconds": 3600,
  "checks": {
    "database": { "status": "ready", "latencyMs": 4 },
    "cache": {
      "provider": "Redis",
      "enabled": true,
      "hits": 1200,
      "misses": 400,
      "hitRatio": 0.75,
      "errors": 0
    },
    "semanticCache": { "provider": "Redis", "embedder": "Hashing", "entries": 128 },
    "metering": { "enqueued": 1600, "written": 1598, "dropped": 0, "failed": 2 }
  },
  "routing": {
    "version": 7,
    "aliases": 4,
    "deployments": 6,
    "configSyncEnabled": true,
    "configSyncSeconds": 5
  }
}
```

`status` is `ready` when the database check passes and `degraded` otherwise. A degraded gateway
still serves traffic by design; it is a signal to investigate, not a reason to remove the pod.

## Panel map

| Panel | Source field / query | Warn when | Page when |
|---|---|---|---|
| Gateway status | `status` | `degraded` for 5 min | any replica degraded and 5xx ratio rising |
| Database latency | `checks.database.latencyMs` | > 50 ms sustained | > 500 ms or `status=unavailable` |
| Cache hit ratio | `checks.cache.hitRatio`, `hits`, `misses` | < 20 % on a repeat workload | cache `errors` rising |
| Semantic index | `checks.semanticCache.entries` | stale or 0 with semantic enabled | semantic lookups timing out |
| Metering queue | `checks.metering.dropped`, `failed` | any `dropped` after a restart | sustained `dropped` growth |
| Routing version | `routing.version` per replica | replicas differ > 1 version | replicas disagree for > 5 min |
| Uptime / restarts | `uptimeSeconds`, `replica` | restart loop | crash loop |
| Request rate | AppRequests `count()` | n/a | traffic drop > 50 % without a deploy |
| Error ratio | AppRequests `Success == false` excluding 4xx | > 1 % | > 5 % for 5 min |
| p95 latency | AppRequests `percentile(DurationMs, 95)` | > 10 s | > 15 s for 15 min |
| Spend and tokens | `/admin/v1/usage/summary` | budget alerts | unexpected spend spike |

## Live checks

```bash
curl -s "$TG/healthz"                       # liveness + version
curl -s "$TG/readyz"                        # database, cache provider, writer counters
curl -s "$TG/admin/v1/system/health" \
  -H "Authorization: Bearer $ADMIN_KEY"     # full dashboard payload
```

Kubernetes and Container Apps use `/healthz` for liveness/startup and `/readyz` for readiness.
Do not point readiness at `/admin/v1/system/health`: it needs an admin key and does more work.

## Azure Monitor panels

Create a workbook or dashboard with the four queries in
[SLO.md § Dashboard queries](SLO.md#dashboard-queries). Recommended layout:

- **Row 1 — golden signals:** request rate, error ratio, p50/p95/p99 latency, cache hit ratio.
- **Row 2 — dependencies:** database latency (from the live health endpoint or SQL metrics),
  Redis errors, provider failure count by status code.
- **Row 3 — data plane:** metering drops, budget rejections, routing version per replica.
- **Row 4 — incidents:** the four alert rules with their current state and the last fired time.

The alert rules are created by the Bicep template. Their names are
`<prefix>-5xx-rate-<suffix>`, `<prefix>-p95-latency-<suffix>`,
`<prefix>-metering-drops-<suffix>` and `<prefix>-probe-failures-<suffix>`; the action group name
is an output of the deployment.

## Notes

- The live endpoint reports **one process**. With several replicas, scrape every pod (or query
  the logs) and compare `routing.version`; a single pod is not a fleet view.
- Writer counters reset on restart. A non-zero `dropped` immediately after a restart is expected
  if the database was down at boot; alert on the rate, not the lifetime total.
- Never add secrets, connection strings or key material to a dashboard payload. The existing
  response is deliberately sanitized and the test asserts that no property name contains `key`.
