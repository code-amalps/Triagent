# Gate G5 - Tenant isolation suite verification

- **Gate:** G5 - 0 cross-tenant access across all endpoints, SignalR, jobs, audit (SEC-001..003).
- **Status:** VERIFIED
- **Commit:** `43bdf4c` (`feat(m4-s09): add full tenant isolation suite`)
- **Date:** 2026-12-30 (UTC; run recorded 2026-12-30 10:59:04Z)
- **Test commands (clean Release build, warnings as errors):**
  - `dotnet clean Triagent.sln --configuration Release -m:1`
  - `dotnet build Triagent.sln --configuration Release --no-restore --warnaserror -m:1`
  - `dotnet test Triagent.sln --configuration Release --no-build --no-restore -m:1`
  - `dotnet test tests/Triagent.IntegrationTests/Triagent.IntegrationTests.csproj --configuration Release --no-build --no-restore -m:1 --filter "FullyQualifiedName~TenantIsolationSuiteTests" --logger "console;verbosity=normal"`
- **Result:** clean Release build passed with 0 warnings and 0 errors; full test run passed 446 unit tests and 69 integration tests; targeted `Security/TenantIsolationSuiteTests` passed 3/3 PostgreSQL-backed cases (SEC-001..SEC-003).

## Output excerpt

```
=== dotnet build (exit 0, summary) ===
Build succeeded.
0 Warning(s)
0 Error(s)
Time Elapsed 00:00:41.01

=== dotnet test Triagent.sln (exit 0) ===
Passed!  - Failed:     0, Passed:   446, Skipped:     0, Total:   446, Duration: 23 s - Triagent.UnitTests.dll (net10.0)
Passed!  - Failed:     0, Passed:    69, Skipped:     0, Total:    69, Duration: 1 m 30 s - Triagent.IntegrationTests.dll (net10.0)

=== targeted TenantIsolationSuiteTests (exit 0, 3 passed) ===
  Passed Triagent.IntegrationTests.Security.TenantIsolationSuiteTests.Sec003_job_queue_and_audit_export_are_tenant_scoped [32 s]
  Passed Triagent.IntegrationTests.Security.TenantIsolationSuiteTests.Sec001_tenant_b_cannot_access_tenant_a_data_on_any_openapi_endpoint [16 s]
  Passed Triagent.IntegrationTests.Security.TenantIsolationSuiteTests.Sec002_signalr_negotiate_auth_and_tenant_group_routing_are_isolated [211 ms]
Total tests: 3
     Passed: 3
```

## Tenant-isolation evidence

- **SEC-001 (all API endpoints):** reads the committed OpenAPI document (43 operations across 32 paths) and probes every operation as a tenant-B Admin against tenant-A ids and unique marker values, with a fail-on-unhandled default and a full-coverage guard. Foreign-id routes return 404; list, search, filter, audit, export and non-id routes return no tenant-A ids or markers; non-id writes affect only tenant-B rows while a byte-identical tenant-A snapshot (all tenant-owned tables plus the tenant row) stays unchanged before and after the probes. Same-`externalId` ticket import is per-tenant, a tenant-B webhook secret cannot spoof tenant A, and a valid tenant-B webhook creates only a tenant-B ticket and enqueues only a tenant-B `RunExecution` job.
- **SEC-002 (SignalR):** negotiate rejects unauthenticated callers and accepts the hub `access_token` query; each connection joins only `tenant:{validated tid}`; the hub exposes no client-callable methods beyond `OnConnectedAsync` handling; the relay and SignalR publisher route tenant-A events only to tenant A's group and tenant-B events only to tenant B's group.
- **SEC-003 (jobs and audit/export):** PostgreSQL job-queue leases preserve tenant ids; `ExpireApprovals` and `ResumeExecution` handlers mutate and audit only their own tenant's approval/execution; a forged mismatched-tenant lease fails closed with a tenant error. `GET /audit-events/export?format=csv` requires the Viewer policy, uses the same filters as `/audit-events` (`executionId`, `correlationId`, `entityType`, `entityId`, `actorType`, `from`, `to`), returns only the caller tenant's rows for Admin and Viewer, yields header-only output when filtering on tenant-A ids/correlation ids, rejects invalid queries with 400, escapes RFC 4180 fields, neutralizes spreadsheet formula prefixes, and `/audit-events` filter isolation matches.
- **Production fixes covered by these tests:** `GET /audit-events/export?format=csv` is implemented through tenant-filtered `IAuditLog`; all documented `/audit-events` filter parameters now carry explicit OpenAPI query metadata; bearer-token `POST /tickets/import` disables form antiforgery; and HMAC-verified anonymous webhook intake opens a verified per-request tenant scope (`RequestTenantScope`) only after signature verification.

## Supporting evidence

- `evidence/2026-12-25/tenant-isolation-tests.log`
- `evidence/2026-12-25/tenant-isolation-checks.log`
- `docs/openapi/triagent.v1.json` (32 paths, 43 operations) and the regenerated Angular typed client.
