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

For the full live payload and the Azure Monitor panels, see [DASHBOARDS.md](DASHBOARDS.md).
The dependency-by-dependency behaviour is in [DEGRADATION.md](DEGRADATION.md), and the alert
thresholds and error-budget queries are in [SLO.md](SLO.md).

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
2. Create additional keys through `POST /admin/v1/keys` (`tenantId`, `teamId`, `defaultApp`,
   `role` = `admin`/`viewer`/`gateway`, `allowLogging`).
3. The plaintext key is returned once; store it in the caller's secret manager.
4. Revoke with `DELETE /admin/v1/keys/{id}`.

### Gateway key rotation (zero downtime)

1. Create the replacement key with the same tenant/team/app and role:
   ```bash
   curl -s -X POST "$TG/admin/v1/keys" -H "Authorization: Bearer $ADMIN_KEY" \
     -H 'Content-Type: application/json' \
     -d '{"role":"gateway","defaultApp":"production","allowLogging":false}'
   ```
2. Store the returned `key` in the caller's secret manager and deploy it to the client.
3. Watch the key list (`GET /admin/v1/keys`) until the old key stops reporting `lastUsedAt`.
4. Revoke the old key: `DELETE /admin/v1/keys/{old-id}`. Revocation is immediate; a revoked key
   receives `401`.
5. Keep the old key's id in the change record. There is no un-revoke; create a new key instead.

For a bootstrap key (`Auth:DevTenantKey` / `Auth:DevAdminKey`), rotate by setting the new value
in the secret store and restarting one replica at a time. The old value keeps working on replicas
that have not restarted, so overlap is expected; remove the old value after the rollout.

### Provider key rotation

Provider credentials are configuration, not database rows. The gateway holds one credential per
provider, so a rotation is a rolling deploy with a short overlap between old and new replicas:

1. Create the new key at the provider. Do not delete the old key yet.
2. Put the new key in the secret store (`Providers__OpenAICompat__ApiKey` via Key Vault /
   Kubernetes Secret / Container Apps secret).
3. Roll one replica (`kubectl rollout restart deployment/<api>`; Container Apps creates a new
   revision). The new replica uses the new key; old replicas keep the old key until replaced.
4. Send a smoke request and check `x-tg-deployment` / the request row for a successful call.
   Watch provider `401`/`403` counts in the logs.
5. Roll the remaining replicas. With `maxUnavailable: 0` the rollout drains one pod at a time.
6. Verify `GET /admin/v1/system/health` and `/readyz`, then delete the old key at the provider.
7. Keep the old key disabled rather than deleted for one cycle if the provider supports it; that
   makes an accidental rollback cheap.

Azure Container Apps: update the Key Vault secret and restart the revision
(`az containerapp revision restart`), or deploy a new revision. A restart is enough because the
secret reference is resolved at revision start. Record the Key Vault secret version in the change
record.

**Never** put provider keys in `ConfigMaps`, the config export bundle, request logs or the
dashboard. The config bundle intentionally excludes gateway keys and secrets.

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

## Config export and import

The admin API can move routing, pricing and budgets between installations without copying the
database or any secret:

```powershell
$env:TOKENGATE_ADMIN_KEY = "tg_admin_..."
./scripts/config-export.ps1 -BaseUrl http://localhost:8080 -OutFile config/production.json
./scripts/config-import.ps1 -BaseUrl http://localhost:8080 -InFile config/production.json -DryRun
./scripts/config-import.ps1 -BaseUrl http://localhost:8080 -InFile config/production.json
```

Direct API:

```bash
curl -s "$TG/admin/v1/config/export" -H "Authorization: Bearer $ADMIN_KEY" -o config.json
curl -s -X POST "$TG/admin/v1/config/import?dryRun=true" \
  -H "Authorization: Bearer $ADMIN_KEY" -H 'Content-Type: application/json' --data @config.json
```

Rules and caveats:

- The bundle contains a format marker, routing config, pricing rows and budget scopes. It
  **excludes gateway keys, key hashes, provider credentials and the user-hash secret**.
- Import is **additive and idempotent**: routing is applied only when it differs from the newest
  persisted version; a price is inserted only when no identical effective-dated row exists; a
  budget is inserted only when its tenant/team/app scope is new. Nothing is deleted.
- Always run `dryRun=true` first. The response reports `routingChanged`, `pricing.inserted`,
  `pricing.skipped`, `budgets.inserted` and `budgets.skipped`.
- Tenant IDs in budget entries must exist on the target installation. Import does not create
  tenants; create them (seed or admin flow) before importing.
- The import is not a backup. Use the database backup for a full restore.
- Treat the bundle as configuration data, not a secret. It contains budget limits and model
  routing that may be commercially sensitive; store it accordingly.

## Migration and rollback

See [MIGRATIONS.md](MIGRATIONS.md) for the full strategy. Short version:

```powershell
# before any migration
./scripts/db-backup.ps1 -Provider Sqlite -ConnectionString "Data Source=App_Data/tokengate.db"

# apply and exit
$env:Database__Provider = "SqlServer"
$env:Database__ConnectionString = "Server=...;Database=tokengate;..."
dotnet run --project src/TokenGate.Api -- --migrate
```

A failed or incompatible migration is rolled back by restoring the pre-migration backup, not by
running `MigrateDown`. For Kubernetes set `migrations.enabled=true` with
`database.provider=SqlServer` and `api.existingSecret`; for the SQLite demo leave
`database.autoMigrate=true`.

## Deploy and roll back (Kubernetes)

```powershell
helm upgrade --install tokengate deploy/helm/tokengate -n tokengate --create-namespace --wait
kubectl rollout status deployment/tokengate-tokengate-api -n tokengate
kubectl get pods -n tokengate -l app.kubernetes.io/instance=tokengate
```

- The chart runs 2 API replicas, an HPA (CPU 70%, min 2, max 10) and a PodDisruptionBudget
  (`minAvailable: 1`). Rolling updates use `maxUnavailable: 0`.
- Migrations: leave `database.autoMigrate=true` for the single-node SQLite demo. For SQL Server,
  set `database.autoMigrate=false`, `migrations.enabled=true` and `api.existingSecret`; the
  pre-upgrade Job applies the schema before the rollout. See [MIGRATIONS.md](MIGRATIONS.md).
- Routing and cache consistency across replicas need Redis and a shared database; see
  `deploy/helm/tokengate/README.md`.
- Roll back with `helm rollback tokengate <revision>` or redeploy the previous image tag. A
  schema rollback is a database restore, not a Helm rollback; take the backup before upgrading.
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
- The template creates four SLO alert rules plus an action group. Pass `-AlertEmail` (or the
  Bicep parameter `alertEmail`) to route email; `alertsEnabled=false` suppresses evaluation for a
  short-lived demo. See [SLO.md](SLO.md) for the thresholds.
- The template writes bootstrap secrets to Key Vault and references them from the container
  app. Deployment parameters are also visible in Azure deployment history; use short-lived
  credentials and a private deployment pipeline for anything beyond a demo.
- Tear down with `az group delete --name tokengate-demo --yes --no-wait`.

## Backup and restore

Two paths exist: the API CLI (works for SQLite and SQL Server without extra tooling) and the
provider's native tooling for managed services.

### API CLI (recommended)

```powershell
# SQLite — VACUUM INTO, consistent while the API serves traffic
./scripts/db-backup.ps1 -Provider Sqlite -ConnectionString "Data Source=App_Data/tokengate.db" `
  -Output backups/tokengate-20261214-120000.db

# Restore — stop the API first. This is destructive.
./scripts/db-restore.ps1 -Provider Sqlite -ConnectionString "Data Source=App_Data/tokengate.db" `
  -InputPath backups/tokengate-20261214-120000.db

# SQL Server — BACKUP DATABASE ... WITH COPY_ONLY, CHECKSUM
./scripts/db-backup.ps1 -Provider SqlServer `
  -ConnectionString "Server=(localdb)\MSSQLLocalDB;Database=TokenGate;Trusted_Connection=True;TrustServerCertificate=True" `
  -Output "$env:TEMP/tokengate.bak"

# Restore — drop and recreate the target database from the backup
./scripts/db-restore.ps1 -Provider SqlServer `
  -ConnectionString "Server=...;Database=TokenGate;..." `
  -InputPath "$env:TEMP/tokengate.bak" -Yes
```

Safety behaviour (covered by `DatabaseOperationTests`):

- The backup target is not overwritten without `--force`.
- The SQLite restore copies the backup next to the live file and verifies it can open and read
  the schema **before** replacing the live database. A corrupt file is rejected and the live
  database is untouched.
- The SQL Server restore runs `RESTORE HEADERONLY` first; a file that is not a readable SQL
  Server backup is rejected before `RESTORE DATABASE`.
- `--restore` without `--yes` exits non-zero without changing anything.

### SQLite details

- `VACUUM INTO` writes a compact, consistent copy. It is safe while the API is running and does
  not need the `-wal`/`-shm` files.
- A raw file copy is only safe with the API stopped. Copy `tokengate.db`, `-wal` and `-shm`
  together, or use `.backup`/`VACUUM INTO`.
- Restore replaces the main file. Remove stale `-wal`/`-shm` files if the API is not running;
  otherwise SQLite may replay a WAL that does not belong to the restored file.

### SQL Server details

- `BACKUP DATABASE` and `RESTORE DATABASE` run on the **database server**, so the path must be
  writable by the SQL Server service, not by the machine running the script. LocalDB and a local
  SQL Server can use a temp path; Azure SQL cannot.
- Azure SQL: use point-in-time restore or `CREATE DATABASE ... AS COPY OF`; `BACKUP DATABASE` is
  not permitted. Keep the built-in retention and test a restore into a new database.
- After restore, start the API and check `/readyz`. Redis spend counters are not part of the
  backup; they are recomputed from request rows where the budget store is database-backed.
- If you use the Helm `migrations.enabled` Job, run the backup before `helm upgrade`, not between
  the Job and the rollout.

### Restore rehearsal

`./scripts/verify-operations.ps1` (SQLite) and `./scripts/verify-sqlserver.ps1` (SQL Server)
execute the whole path: migrate, seed, back up, mutate/delete, restore, verify. The P10c run is
recorded in [operations/2026-12-14-p10c-rehearsal.md](operations/2026-12-14-p10c-rehearsal.md).
Run them after changing backup code or a migration.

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
