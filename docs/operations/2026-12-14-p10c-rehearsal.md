# P10c operations rehearsal — 2026-12-14

This is the execution record for the P10c runbook. It records what actually ran on the
development machine, the observed output, and what was **not** exercised. It is a functional
rehearsal, not a load test and not an SLO measurement.

## Environment

| Item | Value |
|---|---|
| Date | 2026-12-14 |
| OS | Windows 10.0.26300 (Windows 11 Insider) |
| .NET SDK | 10.0.401 |
| SQL Server | SQL Server 2025 (RTM-CU3) 17.0.4025.3, LocalDB `(localdb)\MSSQLLocalDB` |
| API build | Debug, `net10.0` |
| Database (SQLite run) | throwaway file under `%TEMP%\tokengate-operations-*` |
| Database (SQL Server run) | throwaway `TokenGateVerify` on LocalDB |

Raw logs are in `artifacts/p10c/` (gitignored): `verify-operations.log`,
`verify-sqlserver.log`, `duration-operations.txt`, `duration-sqlserver.txt`.

## 1. SQLite end-to-end (22.7 s)

Command:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-operations.ps1
```

What it does: starts the API on SQLite, seeds, writes two requests, exports config, changes
routing, dry-runs and applies the import, takes an online backup, creates and revokes a gateway
key, stops the API, restores the backup, restarts, and reads the usage summary and health payload.

Observed output (verbatim):

```text
1/8 Starting the API with SQLite at ...\tokengate-operations-0075e96c\tokengate.db ...
seed tenant=01JDEV0000000000000000000 tenantKeyCreated=True pricesCreated=2
cache first=MISS second=HIT-EXACT
export format=tokengate.config routing=v0 prices=2 budgets=0
routing after change=v1
import dry-run routingChanged=True pricesInserted=0 budgetsInserted=0
import applied routing=v2 routingChanged=True pricesInserted=0 budgetsInserted=0
backup bytes=204800
rotation A-before=200 B-before=200 A-after=401 B-after=200
SQLite database restored to ...\tokengate-operations-0075e96c\tokengate.db
restored requests=2 promptTokens=14 completionTokens=22 costUsd=0.00000765
health status=ready database=ready meteringWritten=0 routing=v0
Operations runbook rehearsal passed.
```

What the values mean:

- **Cache:** the first identical request is a miss, the second is `HIT-EXACT`.
- **Config transfer:** export v0, then a routing change to v1, then the import restores v0 as
  v2. `pricesInserted=0` and `budgetsInserted=0` are correct: the exported rows already exist, so
  the import is idempotent.
- **Backup:** 204,800 bytes written by `VACUUM INTO` while the API was serving.
- **Key rotation:** two active gateway keys both returned 200; after `DELETE` on key A, key A
  returned 401 and key B still returned 200.
- **Restore:** the two original request rows survived (`requests=2`, 14 prompt + 22 completion
  tokens, `$0.00000765`). The routing version is **v0 after the restore** because the backup was
  taken before the v1/v2 changes. That is correct restore semantics, not a bug.
- **Metering counter:** `meteringWritten=0` after the restart is the new process's counter, not a
  lost row. The restored usage rows prove the data is present.

## 2. SQL Server migrate, backup and restore (17.3 s)

Command:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-sqlserver.ps1
```

What it does: creates a throwaway LocalDB database, applies the SQL Server migration set through
`--migrate`, inserts a marker pricing row, takes a `COPY_ONLY, CHECKSUM` backup, deletes the row,
restores with `RESTORE DATABASE … WITH REPLACE`, and verifies the row is back. The database and
backup are dropped at the end unless `-Keep` is passed.

Observed output (verbatim):

```text
1/6 Resetting database TokenGateVerify ...
2/6 Applying SQL Server migrations ...
    tables=14 migrations=1
3/6 Inserting a verification row ...
4/6 Backing up to ...\tokengate-verify-*.bak ...
Backup written to ...\tokengate-verify-*.bak
5/6 Deleting the row and restoring ...
SQL Server database TokenGateVerify restored from ...\tokengate-verify-*.bak
6/6 Verifying the restored row ...
SQL Server verification passed: migrate, backup and restore.
```

Notes:

- 14 tables and one `__EFMigrationsHistory` row (`20261213075043_InitialSqlServer`).
- The restore path runs `RESTORE HEADERONLY` against the backup before touching the live database;
  a bad file is rejected.
- `BACKUP DATABASE` is not available on Azure SQL. The Azure path is point-in-time restore, not
  this script.

## 3. Other checks in the same phase

| Check | Result |
|---|---|
| `dotnet test --filter FullyQualifiedName~DatabaseOperationTests` | 4/4 pass: SQLite backup/restore, no overwrite without `--force`, corrupt backup rejected without damaging the live DB, restore requires `--yes`. |
| `dotnet test --filter FullyQualifiedName~MigrationTests` | 3/3 pass: SQLite apply, SQL Server assembly selection, SQL Server script has `nvarchar`/`datetimeoffset` and no `SET NULL`. |
| `dotnet test --filter FullyQualifiedName~ConfigTransferTests` | 4/4 pass: export excludes keys, dry-run does not write, idempotent re-import, admin-only. |
| `dotnet test --filter FullyQualifiedName~RuntimeAdminTests` | 3/3 pass, including the sanitized `/admin/v1/system/health` payload. |
| `bicep build deploy/azure/main.bicep` | Compiles with the four alert rules and the action group. |
| `helm lint` / `helm template` / kubeconform | See the chart test notes in `deploy/helm/tokengate/README.md`; the migration Job now rejects SQLite. |

## 4. Not exercised here

| Area | Reason |
|---|---|
| Azure deployment and alert firing | No Azure subscription. The Bicep template compiles; no alert was fired against live telemetry. |
| Docker image build, kind smoke test | No Docker daemon in the development environment. |
| Redis / Redis Stack failure paths | No live Redis service; covered by unit tests with fakes. |
| A real provider and a real key rotation | No provider credentials. The gateway-key rotation above is the in-process equivalent. |
| Production-scale backup time or restore RTO | The test databases are empty apart from seed rows. The timings above are not capacity claims. |

## 5. Re-running

```powershell
./scripts/verify-operations.ps1 -Keep      # keep the temp database and logs for inspection
./scripts/verify-sqlserver.ps1 -Keep       # keep TokenGateVerify and the .bak
```

Both scripts exit non-zero on the first failed assertion, so they can run in CI. The SQL Server
script needs `sqlcmd` and a SQL Server instance; the SQLite script needs only the .NET SDK.
