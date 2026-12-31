# Gate G8 - Idempotency end-to-end verification

- **Gate:** G8 - 100% of duplicate/retry/crash scenarios yield exactly one business effect (REL-001..REL-010).
- **Status:** VERIFIED
- **Commit:** `c3e4917` (`feat(m5-s01): harden idempotency end to end`)
- **Date:** 2026-12-31 (UTC; clean-build gate run recorded 2026-12-31 04:44:49Z to 2026-12-31 04:56:48Z)
- **Test commands (clean Release build of `c3e4917`, warnings as errors, no code changes afterwards):**
  - `dotnet clean Triagent.sln --configuration Release -m:1`
  - `dotnet build Triagent.sln --configuration Release --no-restore --warnaserror -m:1`
  - `dotnet test Triagent.sln --configuration Release --no-build --no-restore -m:1`
  - `dotnet test tests/Triagent.IntegrationTests/Triagent.IntegrationTests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~ReliabilityIdempotencyTests" --logger "console;verbosity=normal"`
  - `dotnet test tests/Triagent.UnitTests/Triagent.UnitTests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~Stale_in_progress_record|FullyQualifiedName~Helpdesk_and_email_writes_replay|FullyQualifiedName~In_progress_conflicting_or_corrupt|FullyQualifiedName~Failed_write_marks|FullyQualifiedName~Repeated_write_with_the_same_idempotency|FullyQualifiedName~Billing_returns_original_response" --logger "console;verbosity=normal"`
- **Check commands (same clean build):**
  - `./scripts/check-openapi.ps1 -NoBuild`
  - `./scripts/check-mock-systems-openapi.ps1 -NoBuild`
  - `./scripts/check-tracker.ps1`
- **Result:** clean Release build passed with 0 warnings and 0 errors; full test run passed 451 unit tests and 80 integration tests; targeted `Reliability/ReliabilityIdempotencyTests` passed 10/10 PostgreSQL-backed cases (REL-001..REL-010) and targeted idempotency unit tests passed 6/6; API OpenAPI drift check, MockSystems OpenAPI drift check and tracker check passed.

## Output excerpt

```
=== dotnet clean (exit 0, summary) ===
Build succeeded.
    0 Warning(s)
    0 Error(s)
Time Elapsed 00:00:09.27

=== dotnet build (exit 0, summary) ===
Build succeeded.
    0 Warning(s)
    0 Error(s)
Time Elapsed 00:02:23.63

=== dotnet test Triagent.sln (exit 0) ===
Passed!  - Failed:     0, Passed:   451, Skipped:     0, Total:   451, Duration: 2 m 10 s - Triagent.UnitTests.dll (net10.0)
Passed!  - Failed:     0, Passed:    80, Skipped:     0, Total:    80, Duration: 2 m 35 s - Triagent.IntegrationTests.dll (net10.0)

=== targeted ReliabilityIdempotencyTests (exit 0, 10 passed) ===
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel001_Duplicate_approval_submit_produces_one_decision_audit_and_one_resume_job [1 s]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel002_Racing_approve_and_reject_decisions_apply_once_with_one_resume_job [7 s]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel003_Double_clicked_ticket_run_creates_one_execution_and_one_job [1 s]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel004_Double_clicked_execution_retry_creates_one_replacement_execution_and_one_job [1 s]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel005_Concurrent_and_sequential_replayed_webhooks_create_one_ticket_and_one_job [868 ms]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel006_Retry_after_connector_failure_reuses_the_key_and_yields_one_refund_effect [584 ms]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel007_Worker_crash_after_connector_success_recovers_stale_in_progress_and_suppresses_duplicate_effect [3 s]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel008_Gateway_replay_returns_stored_results_without_second_connector_effect_for_all_writes [674 ms]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel009_Provider_idempotency_suppresses_duplicate_helpdesk_and_email_writes_with_one_effect_each [209 ms]
  Passed Triagent.IntegrationTests.Reliability.ReliabilityIdempotencyTests.Rel010_Concurrent_billing_writes_yield_exactly_one_credit_cancellation_and_refund_effect [255 ms]
Total tests: 10
     Passed: 10

=== targeted idempotency unit tests (exit 0, 6 passed) ===
  Passed Triagent.UnitTests.MockSystemsTests.Billing_returns_original_response_and_records_duplicate_suppression [2 s]
  Passed Triagent.UnitTests.MockSystemsTests.Helpdesk_and_email_writes_replay_by_idempotency_key_and_count_suppressed_duplicates [1 s]
  Passed Triagent.UnitTests.ToolGatewayTests.In_progress_conflicting_or_corrupt_idempotency_records_fail_closed_without_a_connector_call [9 s]
  Passed Triagent.UnitTests.ToolGatewayTests.Repeated_write_with_the_same_idempotency_context_replays_the_stored_result_without_a_second_effect [624 ms]
  Passed Triagent.UnitTests.ToolGatewayTests.Stale_in_progress_record_is_taken_over_after_the_lease_and_reuses_the_same_key [207 ms]
  Passed Triagent.UnitTests.ToolGatewayTests.Failed_write_marks_the_idempotency_record_failed_and_a_retry_with_the_same_key_executes [46 ms]
Total tests: 6
     Passed: 6

=== checks (all exit 0) ===
OpenAPI drift check passed.
MockSystems OpenAPI drift check passed.
Tracker check passed: 66 stories match; checked stories are logged; verified gates link to evidence.
```

## Idempotency evidence

- **REL-001 duplicate approval submit:** one `200` and seven `409` responses for the same approval decision; exactly one decision audit row and one `ResumeExecution` job.
- **REL-002 racing approve/reject:** concurrent approve and reject decisions produce one winner, one decision audit row and one resume job; the losing decision is refused as a conflict.
- **REL-003/REL-004 double-clicked UI actions:** eight concurrent ticket run requests produce one `202` and seven `409` responses, one execution, its steps and one job; eight concurrent execution retries produce one replacement execution and one job.
- **REL-005 replayed signed webhook:** eight concurrent plus one sequential replay of the same HMAC-signed webhook produce one `created` and eight `duplicate` responses, one ticket and one job.
- **REL-006 retry after connector failure:** a failed write marks the idempotency record failed; a retry with the same key executes and leaves exactly one refund effect in MockSystems while updating the same record.
- **REL-007 worker crash between connector success and DB commit:** a stale `InProgress` record fails closed before `ToolGateway.InProgressLeaseDuration` (2 minutes); after the lease a worker atomically takes over the record and replays the same key, leaving one refund effect (amount 10) and `duplicateSuppressed == 1`.
- **REL-008 gateway replay for all writes:** replaying helpdesk update/note/reply and email writes through the real `ToolGateway` returns stored responses deep-equal to the first response with no second MockSystems effect.
- **REL-009 MockSystems provider idempotency:** concurrent helpdesk/email writes with the same `Idempotency-Key` yield one effect each with `duplicateSuppressed` increments, a mismatched-key reuse returns `422`, and an over-long key returns `400`.
- **REL-010 concurrent billing writes:** concurrent credit, cancellation and refund writes each yield exactly one MockSystems effect with duplicate suppression counted; the gateway unique-constraint race is handled without a second effect.
- **Production changes exercised:** atomic stale-`InProgress`/`Failed` idempotency claim in `ToolGateway`; transaction-scoped PostgreSQL advisory locks in `ApprovalEndpoints` (approve/reject) and `ExecutionEndpoints` (run/retry); `PostgresJobQueue.EnqueueAsync` enlistment in the ambient transaction; optional `Idempotency-Key` handling with stored-response replay and `duplicateSuppressed` for helpdesk/email writes in `MockSystemsState`/`MockSystemsApi`.
- **Qualification:** the reliability scenarios run against PostgreSQL 17 (Testcontainers), the real API endpoints, `ToolGateway`, connectors and a loopback MockSystems host with synthetic data; they prove exactly one business effect through MockSystems effect counts and `duplicateSuppressed`, not model accuracy.

## Supporting evidence

- `evidence/2026-12-31/idempotency-tests.log`
- `evidence/2026-12-31/idempotency-checks.log`
- `tests/Triagent.IntegrationTests/Reliability/ReliabilityIdempotencyTests.cs`
- `tests/Triagent.IntegrationTests/Reliability/ReliabilitySupport.cs`
