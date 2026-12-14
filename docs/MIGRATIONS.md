# Database migrations

TokenGate ships two EF Core migration sets because column types are resolved when the migration
is generated:

| Provider | Assembly | Migrations |
|---|---|---|
| SQLite | `src/TokenGate.Persistence/Migrations` | `20261213075211_TeamKeyDeleteBehavior` (current head) |
| SQL Server | `src/TokenGate.Persistence.SqlServer/Migrations` | `20261213075043_InitialSqlServer` (current head) |

The API chooses the assembly from `Database:Provider`. SQLite and Azure SQL are both supported;
the SQL Server set is what the Bicep template and the Helm SQL Server values use.

## Applying migrations

### Local / single node

```powershell
# SQLite (default)
$env:Database__Provider = "Sqlite"
$env:Database__ConnectionString = "Data Source=App_Data/tokengate.db"
dotnet run --project src/TokenGate.Api -- --migrate

# SQL Server
$env:Database__Provider = "SqlServer"
$env:Database__ConnectionString = "Server=(localdb)\MSSQLLocalDB;Database=TokenGate;Trusted_Connection=True;TrustServerCertificate=True"
dotnet run --project src/TokenGate.Api -- --migrate
```

`--migrate` applies the migrations and exits without starting Kestrel. It is safe to run more than
once: EF records applied migrations in `__EFMigrationsHistory`.

### Startup auto-migration

`Database:AutoMigrate=true` (the default) makes the host apply migrations at startup with
fail-fast behaviour: a failed migration stops the process instead of serving traffic against a
partial schema. Use it for a single replica or a demo. For multiple replicas use one migration
Job before the rollout, or accept that each replica calls `MigrateAsync` and the EF migration lock
serialises them.

### Kubernetes

`deploy/helm/tokengate` has an opt-in pre-install/pre-upgrade Job:

```yaml
database:
  provider: SqlServer
  autoMigrate: false
migrations:
  enabled: true
api:
  existingSecret: tokengate-secrets   # created out of band
```

```bash
helm upgrade --install tokengate deploy/helm/tokengate -n tokengate --create-namespace --wait
kubectl logs job/tokengate-tokengate-migrate -n tokengate
```

The Job must read `Database__ConnectionString` from `api.existingSecret`, because a pre-install
hook runs before Helm creates the chart's own Secret. `migrations.enabled` is rejected for SQLite:
the Job does not mount the SQLite volume, so it would migrate an empty database. Use
`Database:AutoMigrate=true` for the single-node SQLite demo instead.

### Azure Container Apps

The Bicep template sets `Database:AutoMigrate=true`. For a controlled rollout, deploy a one-off
Container Apps Job or run the API image with `--migrate` from a pipeline step before switching
traffic; then set `Database__AutoMigrate=false`.

## Pre-migration checklist

1. **Take a backup** with `scripts/db-backup.ps1` (see [RUNBOOK.md](RUNBOOK.md#backup-and-restore)).
   A migration is the one operation that can destroy data without a code deploy.
2. Read the migration diff in review. Look for `DropColumn`, `DropTable`, `AlterColumn`, new
   non-nullable columns without defaults, and index/constraint changes.
3. Confirm the target provider. Do not apply the SQLite set to SQL Server or vice versa.
4. For SQL Server, confirm `__EFMigrationsHistory` contains the expected head; for SQLite, the
   same table in the file.
5. Announce the window. A destructive migration needs a maintenance window; an additive one does
   not.

## Rollback strategy

EF Core migrations are forward-only in this repository: there are no generated down scripts and
the deploy path never calls `MigrateDown`. Roll back by restoring the pre-migration backup.

| Scenario | Rollback |
|---|---|
| Migration failed before commit | Fix the migration, restore the backup if a partial change was committed, rerun. |
| Migration applied, old image still compatible | Redeploy the previous image; the schema is additive, so no database action. |
| Migration applied, old image incompatible | Restore the backup, then redeploy the previous image. |
| SQLite | Stop the API, replace the file with the backup (`scripts/db-restore.ps1`), start the API. |
| SQL Server | `scripts/db-restore.ps1` issues `RESTORE DATABASE … WITH REPLACE`; the target DB is dropped and recreated. |
| Azure SQL | Use point-in-time restore or a database copy; `BACKUP DATABASE` is not permitted on managed Azure SQL. |

Version the backup with the migration id and keep it until the next successful production
deploy plus one backup cycle. A backup that has never been restored is a hope, not a backup; the
P10c rehearsal restores both providers once and records the result in
[operations/2026-12-14-p10c-rehearsal.md](operations/2026-12-14-p10c-rehearsal.md).

## Writing a safe migration

Use expand/contract for anything that changes an existing column:

1. **Expand**: add the new nullable column or table, deploy code that writes both shapes and
   reads the old one.
2. **Backfill** in batches; keep the write path dual until the backfill is complete.
3. **Switch reads** to the new shape; deploy.
4. **Contract** in a later release: drop the old column/table once no deployed version reads it.

Rules that have caught real incidents:

- Never rename a column in one release. Add, dual-write, backfill, drop later.
- Add non-nullable columns with a default or as nullable first; SQL Server rejects a non-nullable
  column without a default on a non-empty table.
- Keep migrations small and single-purpose. A failed batch should be easy to reason about.
- Do not edit an applied migration. Add a new one.
- SQLite cannot drop a column in place on older versions; EF rebuilds the table. Take a backup
  first, and expect the operation to rewrite the file.
- SQL Server multiple cascade paths fail at apply time. `ApiKeys.TeamId -> Teams` is
  `DeleteBehavior.NoAction` for this reason; the API refuses to delete a team that still has keys
  or budgets.

## Generating a new migration

```powershell
# SQLite
dotnet ef migrations add <Name> --project src/TokenGate.Persistence --startup-project src/TokenGate.Persistence

# SQL Server
dotnet ef migrations add <Name> --project src/TokenGate.Persistence.SqlServer --startup-project src/TokenGate.Persistence.SqlServer
```

Review both the migration and the model snapshot. Commit them together. Run
`dotnet test --filter FullyQualifiedName~MigrationTests`; the suite checks that the SQL Server
assembly is selected, that the generated script uses `nvarchar`/`datetimeoffset`, and that it
contains no `SET NULL` cascade.

## Verification after a migration

```sql
-- SQL Server
SELECT MigrationId, ProductVersion FROM __EFMigrationsHistory ORDER BY MigrationId;
SELECT COUNT(*) FROM sys.tables;

-- SQLite
SELECT MigrationId, ProductVersion FROM __EFMigrationsHistory ORDER BY MigrationId;
SELECT COUNT(*) FROM sqlite_master WHERE type = 'table';
```

Then start the API and check `/readyz` (`database: ready`) and
`GET /admin/v1/system/health` (database latency, routing version). A migration that applied but
left the app unable to start is a rollback, not a debugging session.

## Known failure modes

| Symptom | Cause | Action |
|---|---|---|
| `Migration … was not applied` at startup | `AutoMigrate=false` and the Job did not run | Run `--migrate`, then restart. |
| `database is locked` (SQLite) | Two writers or a long backup | Stop the second writer; retry; never delete the `-wal` file by hand. |
| `Error 1785` (SQL Server) | Multiple cascade paths | Change one relationship to `NoAction`; add a migration. |
| `Login failed` / timeout | Wrong provider or connection string | Check `Database:Provider` matches the migration set and secret. |
| App exits at startup after a bad migration | Fail-fast is enabled | Restore the backup, fix the migration, redeploy. |
| `__EFMigrationsHistory` empty on an existing DB | Database was restored from a pre-EF copy or pointed at the wrong DB | Stop, inspect the database, and restore the correct backup. |
