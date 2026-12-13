# Runbook

Operational procedures for a TokenGate deployment. Commands assume the API is reachable at
`$TG` and the admin key is in `$ADMIN_KEY`.

## Start, stop and verify

### Local (SQLite + memory cache)

```powershell
./scripts/run-local.ps1      # if present; otherwise:
dotnet run --project src/TokenGate.Api -c Release
```

```bash
curl -s http://localhost:5080/healthz
curl -s http://localhost:5080/readyz
```

`/healthz` returning `ok` means the process is alive. `/readyz` also checks the database and
reports the cache provider plus writer counters. A degraded readiness response still serves
traffic by design; investigate before scaling out.

### Containers

```bash
docker compose -f deploy/docker-compose.yml up --build
# API  http://localhost:8080
# UI   http://localhost:8081
```

### Stop

Send `SIGTERM` / `docker stop`; the host waits up to `Limits:ShutdownTimeoutSeconds` for
in-flight requests and the metering writer. A second signal terminates immediately.

## First checks when something is wrong

1. `GET /healthz` — is the process up?
2. `GET /readyz` — database reachable, cache provider, writer `enqueued`/`written`/`dropped`/`failed`.
3. Admin overview — `GET /admin/v1/overview` with the admin key.
4. Recent requests — `GET /admin/v1/requests?limit=20`.
5. API logs — provider errors, circuit-breaker events and cache failures are logged with
   request ids; prompt bodies are not logged to application logs.

## Incident playbooks

### Cache latency or errors

- Check `/readyz`; a Redis outage should degrade to misses, not errors.
- `GET /admin/v1/cache/stats` reports hit rates and semantic index size.
- If the semantic index is failing, set `Cache:SemanticEnabled=false` or raise
  `Cache:SemanticTimeoutMs`; semantic lookups are fail-open.
- Purge a bad cached answer with `POST /admin/v1/cache/purge` (all) or send
  `x-tg-cache: refresh` on the affected request.

### Provider 429s, 5xx or timeouts

- Inspect provider errors on the request rows and the circuit state in the admin routing view.
- Fallback chains are configured per alias; confirm the chain has a healthy second target.
- Raise `Routing:Resilience:CircuitBreakSeconds` only after the provider recovers; shortening it
  during an outage increases load on a failing dependency.
- Sustained gateway `504`s with a healthy provider usually mean `Limits:RequestTimeoutSeconds`
  is below the provider's p99. Raise it or route that workload to a faster deployment.

### Database unavailable

- Responses continue; telemetry is buffered and then dropped when the queue is full.
- `/readyz` reports `database: unavailable` and writer `failed` grows.
- Restore connectivity, then verify the writer drains (`written` increases). Missing rows are
  not replayed automatically.
- SQLite: confirm the volume is writable and the disk is not full.

### Rate limiting complaints

- `429` responses include `Retry-After` and the three `x-ratelimit-*` headers.
- Per-key limits are process-local today. With multiple replicas the effective limit is
  `RequestsPerMinute × replicas` unless an external limiter is added; document this when
  scaling.
- Adjust `RateLimit:RequestsPerMinute` and `RateLimit:Burst`, or disable for a trusted internal
  caller.

### Budget hard stop

- `429` with `code: budget_exceeded` means a hard limit is reached. The admin budgets screen
  shows the period, spent amount and remaining amount.
- Increasing the limit takes effect on the next request; spend is reconciled from request rows.

### Replicas disagree about routing

- An admin routing update is persisted, then each replica applies it on its next
  `Cluster:ConfigSyncSeconds` poll (default 5 s). Short delays are expected; check `createdAt`
  and `version` in `GET /admin/v1/routing/versions`.
- A version that fails validation is skipped and the previous config stays live; look for
  `Routing version <n> failed validation` in the logs.
- If a replica never catches up, confirm it can read `ConfigVersions` (`/readyz` database check)
  and that `Cluster:ConfigSyncEnabled` is not `false` for that deployment.
- To force a full resync, restart the replica; it applies the newest version at startup.

### Kubernetes pods not becoming ready

- `kubectl describe pod` — check the startup probe on `/healthz` first, then the readiness probe
  on `/readyz`.
- `/readyz` reports database and cache state. A database connection string problem keeps the pod
  unready even though the process is alive.
- SQLite on a ReadWriteOnce volume only works when both replicas land on the same node. On a
  multi-node cluster switch to SQL Server, or the second pod stays `Pending` on the volume.
- With 2 replicas and a PodDisruptionBudget of `minAvailable: 1`, a node drain moves one pod at a
  time. That is intentional.

## Key management

### Bootstrap keys

The first tenant and admin keys come from `Auth:DevTenantKey` / `Auth:DevAdminKey` at startup.
They are seeded only when missing.

1. Set strong values before the first production start; never keep the shipped defaults.
2. Create additional keys through `POST /admin/v1/keys` (`tenant`, `team`, `app`, role,
   logging consent, budget).
3. The plaintext key is returned once; store it in the caller's secret manager.
4. Revoke with `POST /admin/v1/keys/{id}/revoke`.

### Provider key rotation

1. Add the new provider key to the environment or Key Vault.
2. Deploy a new revision / restart. Old requests in flight use the old key until the process
   exits.
3. Verify traffic with `/readyz` and a smoke request.
4. Remove the old key from the secret store.

### User hash secret

Rotating `Auth:UserHashSecret` changes every stored `UserHash`; sticky experiment assignment and
user-level joins are reset. Rotate only with a planned migration.

## Routing changes

```bash
curl -s "$TG/admin/v1/routing" -H "Authorization: Bearer $ADMIN_KEY"
curl -s -X PUT "$TG/admin/v1/routing" \
  -H "Authorization: Bearer $ADMIN_KEY" -H 'Content-Type: application/json' \
  --data @routing.json
```

Validation failures return `400 invalid_routing_config` with a list of errors and change nothing.
Each accepted update stores a version; `GET /admin/v1/routing/versions` lists them. To roll
back, fetch the previous version and PUT it again.

## Deploy and roll back (Kubernetes)

```powershell
helm upgrade --install tokengate deploy/helm/tokengate -n tokengate --create-namespace --wait
kubectl rollout status deployment/tokengate-tokengate-api -n tokengate
kubectl get pods -n tokengate -l app.kubernetes.io/instance=tokengate
```

- The chart runs 2 API replicas, an HPA (CPU 70%, min 2, max 10) and a PodDisruptionBudget
  (`minAvailable: 1`). Rolling updates use `maxUnavailable: 0`.
- Routing and cache consistency across replicas need Redis and a shared database; see
  `deploy/helm/tokengate/README.md`.
- Roll back with `helm rollback tokengate <revision>` or redeploy the previous image tag.
- The single-node kind smoke test (`deploy/kind/smoke.ps1`) checks two replicas, a shared cache
  hit and routing propagation.

## Deploy and roll back (Azure Container Apps)
```powershell
./deploy/azure/deploy.ps1 -DryRun
./deploy/azure/deploy.ps1 -ResourceGroup tokengate-demo
```

- Container Apps keeps revision history. Roll back with
  `az containerapp revision list` then `az containerapp ingress traffic set` to the previous
  revision, or redeploy the previous image tag.
- The template writes bootstrap secrets to Key Vault and references them from the container
  app. Deployment parameters are also visible in Azure deployment history; use short-lived
  credentials and a private deployment pipeline for anything beyond a demo.
- Tear down with `az group delete --name tokengate-demo --yes --no-wait`.

## Backup and restore

### SQL Server / Azure SQL

- Azure SQL: use point-in-time restore or a copy to a new database.
- Self-hosted SQL Server: full/differential/log backups as usual; the gateway schema is
  ordinary EF Core tables.
- After restore, start the API and check `/readyz`. Spend counters are recomputed from request
  rows where the budget store is database-backed.

### SQLite

- Stop the API or use the SQLite backup API; do not copy a database while a WAL is being
  written.
- With the API stopped, copy `tokengate.db`, `-wal` and `-shm`, or run
  `sqlite3 tokengate.db ".backup 'backup.db'"`.
- Restore by replacing the three files and starting the API.

## Load and capacity

- `./scripts/loadtest.ps1` records loopback throughput and latency on the current machine in
  `docs/benchmark/load-test.md`. Re-run it after meaningful pipeline changes.
- The script disables rate limiting to measure the full path. For capacity planning, run with
  production limits enabled and a real provider (or a provider simulator with realistic
  latency).
- Scale Container Apps with the HTTP concurrency rule (`concurrentRequests: 50` in the Bicep
  template) or adjust `minReplicas` / `maxReplicas`.

## Scheduled jobs

- Evaluation worker: polls every `Evaluation:WorkerIntervalSeconds`, judges
  `Evaluation:SampleRate` of eligible requests.
- Payload retention: delete rows older than `PayloadLogging:RetentionDays`; run the cleanup on a
  schedule or wire it to the maintenance job described in the deployment docs.
- Key usage flush: the API flushes in-memory API key usage periodically; a hard restart can
  lose the last interval, which is acceptable for dashboards but not for billing.

## Health of the benchmark artifacts

- `./scripts/bench.ps1` regenerates the mock benchmark and report.
- `./scripts/semantic-tune.ps1` regenerates the threshold tuning tables.
- If a price table or workload changes, regenerate the report and update the README table from
  the generated aggregate CSV. Never hand-edit benchmark numbers.
