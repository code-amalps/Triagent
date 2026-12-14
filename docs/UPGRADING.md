# Upgrade guide

Upgrades are rolling and backup-first. This guide covers the current release and the general
procedure; the changelog lists per-release details.

## Before any upgrade

1. Read [CHANGELOG.md](https://github.com/code-amalps/Triagent/blob/development/CHANGELOG.md)
   for the target version and [docs/MIGRATIONS.md](MIGRATIONS.md) for schema changes.
2. Take a backup with `./scripts/db-backup.ps1` (or the managed database's snapshot). Keep it
   until the new version has served traffic for at least one backup cycle.
3. Export the portable configuration if routing/pricing/budgets changed recently:
   `./scripts/config-export.ps1 -OutFile config/pre-upgrade.json`.
4. Note the current image tag/digest and Helm revision. That is the rollback target.
5. Check the migration is additive. If it drops or rewrites data, schedule a maintenance window.

## General procedure

1. Pull the new image tag; do not use `latest` in production.
2. Apply migrations with the new image: `--migrate`, or the Helm Job, or startup
   `Database:AutoMigrate=true` for a single replica.
3. Roll one replica. Check `/healthz` (version changed), `/readyz` and
   `/admin/v1/system/health`.
4. Send a smoke completion and confirm a request row and cost appear.
5. Roll the rest. With `maxUnavailable: 0` the old capacity stays available.
6. Verify the dashboard footer and `/healthz` report the new version on every replica.
7. Keep the old image available for the rollback window.

### Docker Compose

```bash
docker compose -f deploy/docker-compose.yml pull
docker compose -f deploy/docker-compose.yml up -d
```

### Kubernetes / Helm

```bash
helm upgrade --install tokengate deploy/helm/tokengate -n tokengate \
  --set api.image.tag=1.0.0 --wait
kubectl rollout status deployment/tokengate-tokengate-api -n tokengate
```

For SQL Server, set `database.autoMigrate=false`, `migrations.enabled=true` and
`api.existingSecret` so the pre-upgrade Job applies the schema before the pods.

### Azure Container Apps

Update the image in Bicep/`deploy/azure/deploy.ps1`, deploy a new revision, verify, then move
100 % of traffic. Roll back by moving traffic to the previous revision.

## 0.1.0 â†’ 1.0.0

This is the first stable release. There is no automatic downgrade.

| Area | Change | Action |
|---|---|---|
| Database | Both providers now use EF Core migrations (`MigrateAsync`); SQL Server previously used `EnsureCreated` | Take a backup. Start the 1.0 image with `--migrate` or `AutoMigrate=true`. A database created by `EnsureCreated` has no `__EFMigrationsHistory`; inspect it and restore/rebuild into a migrated database rather than applying the initial migration blindly. |
| SQL Server | Migrations live in `TokenGate.Persistence.SqlServer`; `ApiKeys.TeamId` is `NO ACTION` | No manual SQL. The API refuses to delete a team with keys or budgets. |
| Helm | DB/Redis connection strings moved to a Secret; migration Job is opt-in | Set `database.connectionString`/`redis.connectionString` as before; the chart renders them into a Secret. If you used `migrations.enabled`, set `api.existingSecret` first. |
| Config | New `GET /admin/v1/config/export` and `POST /admin/v1/config/import` | Optional. Import is additive and idempotent; dry-run first. |
| Ops | New `--backup`, `--restore`, `--migrate` CLI modes | Use the scripts in `scripts/`; stop the API before a SQLite restore. |
| Images | `ghcr.io/code-amalps/tokengate-api` and `-ui` now carry SBOM/provenance on release tags | Pin the version tag or digest, not `latest`. |
| UI | Footer version comes from `/healthz` | No action. |
| API | `/healthz` already returned `version`; unchanged shape | No action. |

## Rolling back

- **Application only:** redeploy the previous image/revision. If the migration was additive this
  is safe.
- **Application and schema:** restore the pre-upgrade backup, then redeploy the previous image.
  EF migrations are forward-only here; there is no `MigrateDown` path.
- **SQLite:** stop the API, restore the file with `scripts/db-restore.ps1`, start the previous
  image.
- **SQL Server:** `scripts/db-restore.ps1` performs `RESTORE DATABASE â€¦ WITH REPLACE`. For Azure
  SQL use point-in-time restore or a database copy.
- Redis spend counters are not in the database backup; they reconcile from request rows where the
  budget store is database-backed.

## Compatibility promise

Within 1.x:

- Existing endpoints and documented request/response fields keep working.
- New configuration keys have defaults; a config file from 1.0 does not need edits to boot.
- Database changes are additive. A 1.x image can read a schema created by an earlier 1.x image,
  but not necessarily the reverse after a migration; roll back with the backup.
- Helm values and Bicep parameters are not removed without a deprecation notice.

See [RELEASING.md](RELEASING.md) for the full SemVer policy.
