# TokenGate Helm chart

Deploys the TokenGate API, the Angular dashboard and an optional Redis onto Kubernetes.

The chart is the multi-instance target: it sets pod anti-affinity-free defaults, rolling
updates with `maxUnavailable: 0`, a PodDisruptionBudget, an HPA, non-root security contexts,
probes and graceful termination. The API replicas coordinate through the shared database
(routing versions) and Redis (exact cache, spend counters).

## What is created

| Resource | Notes |
|---|---|
| API Deployment + Service | 2 replicas by default, `/healthz` liveness, `/readyz` readiness |
| API HPA (autoscaling/v2) | CPU target 70%, min 2, max 10 |
| API PodDisruptionBudget | `minAvailable: 1` |
| API PersistentVolumeClaim | SQLite demo mode; 1 GiB ReadWriteOnce |
| UI Deployment + Service | unprivileged nginx on 8080, proxies `/v1` and `/admin` to the API |
| Redis Deployment + Service | optional, plain Redis 7 (no RediSearch) |
| ConfigMap + Secret | settings and bootstrap keys |
| ServiceAccount | `automountServiceAccountToken: false` |
| Ingress | optional |

## Install

```bash
helm upgrade --install tokengate deploy/helm/tokengate \
  --namespace tokengate --create-namespace \
  --set api.image.tag=1.0.0 \
  --set ui.image.tag=1.0.0
```

Images must be reachable from the cluster. The defaults point at
`ghcr.io/code-amalps/tokengate-api` and `.../tokengate-ui`.

Without an ingress, use two port-forwards:

```bash
kubectl port-forward -n tokengate service/tokengate-api 8080:8080
kubectl port-forward -n tokengate service/tokengate-ui 8081:8080
```

Sign in to the dashboard with the admin key:

```bash
kubectl get secret -n tokengate tokengate-secrets \
  -o jsonpath='{.data.Auth__DevAdminKey}' | base64 -d
```

## Secrets

When `api.existingSecret` is empty the chart creates a Secret with these keys:

| Key | Meaning |
|---|---|
| `Auth__DevTenantKey` | bootstrap gateway key (`tg_live_...`) |
| `Auth__DevAdminKey` | bootstrap admin key (`tg_admin_...`) |
| `Auth__UserHashSecret` | HMAC secret for user identifiers |
| `Providers__OpenAICompat__ApiKey` | optional provider key |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | optional Azure Monitor connection string |

For production, create the Secret out of band (SOPS, External Secrets, Vault) and set:

```bash
helm upgrade --install tokengate deploy/helm/tokengate \
  --set api.existingSecret=tokengate-secrets
```

Helm stores chart values in release history; do not treat chart values as a secret manager.
The default values are placeholders and are rejected only by your conscience, not by the API.

## Migrations

The default single-node SQLite path uses `database.autoMigrate=true`: the API applies the schema
at startup against the mounted volume. That is the only correct option for SQLite here, because
the migration Job does not mount the volume.

For SQL Server, disable startup migration and run the chart's pre-install/pre-upgrade Job:

```yaml
database:
  provider: SqlServer
  connectionString: "Server=...;Database=tokengate;..."
  autoMigrate: false
migrations:
  enabled: true
api:
  existingSecret: tokengate-secrets
```

The Job must read the connection string from `api.existingSecret`: a Helm pre-install hook runs
before the chart creates its own Secret or ConfigMap. `migrations.enabled` therefore fails the
template when `api.existingSecret` is empty, and also when `database.provider` is not `SqlServer`.
See [docs/MIGRATIONS.md](../../../docs/MIGRATIONS.md) for rollback (restore the pre-upgrade
backup) and expand/contract rules.

## Multi-replica behaviour

| Concern | Default | Multi-replica consequence |
|---|---|---|
| Request rows | SQLite on a ReadWriteOnce PVC | Works on a single-node cluster (kind/minikube). On a multi-node cluster set `database.provider=SqlServer` and a connection string. |
| Routing updates | `Cluster__ConfigSyncEnabled=true`, poll every 5 s | Every replica applies the newest persisted version within the poll interval. |
| Exact cache | Redis | Shared across replicas. |
| Semantic cache | Disabled | Plain Redis has no RediSearch. If enabled against plain Redis, each replica has its own in-memory semantic index. |
| Spend/budgets | Redis | Shared counters. Keep `budgets.store=Redis` for multi-replica budget enforcement. |
| Rate limiting | Process-local token bucket | With N replicas a key can send roughly N × `RateLimit__RequestsPerMinute`. Use an external limiter for hard quotas. |
| Telemetry | Per-replica writer | Idempotent inserts keyed by request ULID; duplicates are dropped row by row instead of discarding a batch. |

## kind smoke test

Requires Docker, `kind`, `kubectl` and `helm`. From the repository root:

```powershell
./deploy/kind/smoke.ps1
```

The script creates a single-node kind cluster, builds and loads both images, installs the
chart with 2 API replicas, waits for rollout, and checks:

- `/healthz` and `/readyz` return healthy on both replicas
- a repeated prompt is served from the shared exact cache (`x-tg-cache: HIT-EXACT`)
- an admin routing update is visible on both replicas within the sync window
- pods run as non-root with dropped capabilities

Delete the cluster with `./deploy/kind/smoke.ps1 -Cleanup` or
`kind delete cluster --name tokengate`.

This script is documented but was **not executed in the development environment** because no
Docker daemon was available. Treat it as the acceptance procedure, not as a recorded result.

## Validate without a cluster

```bash
helm lint deploy/helm/tokengate
helm template tokengate deploy/helm/tokengate > /tmp/tokengate.yaml
```

CI runs the lint and template steps and validates the rendered manifests with kubeconform.

## Uninstall

```bash
helm uninstall tokengate -n tokengate
kubectl delete pvc -n tokengate -l app.kubernetes.io/instance=tokengate
```
