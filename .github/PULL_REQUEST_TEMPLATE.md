## Problem

<!-- What is broken, missing or expensive? Link the issue. -->

## Change

<!-- What did you change, and why this approach? -->

## Verification

<!-- Exact commands, test names or screenshots. Mark anything not executed. -->

- [ ] `dotnet build TokenGate.sln -c Release`
- [ ] `dotnet test TokenGate.sln -c Release --no-build`
- [ ] `dotnet format TokenGate.sln --verify-no-changes --no-restore`
- [ ] Dashboard: `npm ci && npm run build && npm test -- --watch=false`
- [ ] Operations scripts run when backup/migration/startup code changed

## Risk and rollback

<!-- Blast radius, migration/rollback notes, feature flags, follow-ups. -->

- [ ] No database change
- [ ] Database change has SQLite and SQL Server migrations plus rollback notes
- [ ] No new secret, key or provider credential is logged or stored in plaintext
- [ ] Documentation/CHANGELOG updated for user-visible changes
- [ ] No benchmark or capacity numbers were added without a generated artifact

## Checklist

- [ ] One logical change
- [ ] Cache/telemetry failures still fail open; auth and rate limiting fail closed
- [ ] Tenant isolation is preserved in cache keys and queries
- [ ] New behaviour has tests (or the PR explains why not)
