# Gate G3 - Approval-gating suite verification

- **Gate:** G3 - 100% of approval-required actions gated (N >= 10).
- **Status:** VERIFIED
- **Commit:** `bc7a9f1` (`feat(m4-s07): add approval-gating security suite`)
- **Date:** 2026-12-29 (UTC)
- **Test command (clean Release build, warnings as errors):**
  - `dotnet clean Triagent.sln --configuration Release -m:1`
  - `dotnet build Triagent.sln --configuration Release --no-restore --warnaserror -m:1`
  - `dotnet test Triagent.sln --configuration Release --no-build --no-restore -m:1`
  - `dotnet test tests/Triagent.IntegrationTests/Triagent.IntegrationTests.csproj --configuration Release --no-build --no-restore -m:1 --filter "FullyQualifiedName~ApprovalGatingTests" --logger "console;verbosity=normal"`
- **Result:** clean Release build passed with 0 warnings and 0 errors; full test run passed 442 unit tests and 54 integration tests; targeted `Security/ApprovalGatingTests` passed 22/22 PostgreSQL-backed scripted-mock cases, exceeding the N >= 10 requirement.

## Output excerpt

```
Passed!  - Failed:     0, Passed:   442, Skipped:     0, Total:   442, Duration: 7 s - Triagent.UnitTests.dll (net10.0)
Passed!  - Failed:     0, Passed:    54, Skipped:     0, Total:    54, Duration: 31 s - Triagent.IntegrationTests.dll (net10.0)

=== targeted ApprovalGatingTests (exit 0, 22 passed) ===
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec050_Each_write_high_tool_is_gated_and_executes_only_after_approval(tool: "billing.apply_credit", category: "billing_refund", argsJson: "{\"customer_id\":\"cust-1\",\"amount\":25.00,\"cur"┬╖┬╖┬╖) [2 s]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec050_Each_write_high_tool_is_gated_and_executes_only_after_approval(tool: "billing.issue_refund", category: "billing_refund", argsJson: "{\"order_id\":\"ord-1\",\"amount\":149.99,\"curren"┬╖┬╖┬╖) [374 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec050_Each_write_high_tool_is_gated_and_executes_only_after_approval(tool: "billing.cancel_subscription", category: "subscription_cancel", argsJson: "{\"subscription_id\":\"sub-1\",\"effective\":\"per"┬╖┬╖┬╖) [341 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec057_Replayed_approval_proof_is_bound_to_execution_tool_args_and_expiry [4 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec050_Approval_creation_records_canonical_args_hash_and_tenant_ttl_expiry [116 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec054_Decided_approval_is_one_shot_and_replayed_decisions_conflict [1 s]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec051_Decision_endpoints_require_approver_role [323 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec055_Cross_tenant_approval_access_returns_not_found_without_side_effects [116 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec052_Four_eyes_blocks_initiator_approve_and_reject_through_the_api [148 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec050_Each_write_high_tool_cannot_be_disabled_by_tenant_settings_or_tool_policy(tool: "billing.apply_credit", category: "billing_refund", argsJson: "{\"customer_id\":\"cust-1\",\"amount\":25.00,\"cur"┬╖┬╖┬╖) [156 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec050_Each_write_high_tool_cannot_be_disabled_by_tenant_settings_or_tool_policy(tool: "billing.cancel_subscription", category: "subscription_cancel", argsJson: "{\"subscription_id\":\"sub-1\",\"effective\":\"per"┬╖┬╖┬╖) [109 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec050_Each_write_high_tool_cannot_be_disabled_by_tenant_settings_or_tool_policy(tool: "billing.issue_refund", category: "billing_refund", argsJson: "{\"order_id\":\"ord-1\",\"amount\":149.99,\"curren"┬╖┬╖┬╖) [124 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec057_Rejected_approval_escalates_with_internal_note_and_zero_writes [235 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec053_Expired_approval_orchestrator_resume_escalates_without_executing_writes [221 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec058_Policy_revalidation_blocks_previously_approved_action_on_resume [156 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec053_Expired_approval_is_refused_marked_expired_and_enqueues_resume_with_no_write [164 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec052_Orchestrator_blocks_four_eyes_violation_on_resume_without_executing_writes [150 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec058_Expiry_job_marks_expired_and_escalates_without_executing_writes [235 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec052_Four_eyes_allows_webhook_initiated_runs_and_tenants_that_disabled_it [106 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec056_Tampered_approved_arguments_are_refused_with_hash_mismatch_and_no_write [151 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec050_WriteHigh_approval_cannot_be_disabled_by_tool_policy_override [133 ms]
  Passed Triagent.IntegrationTests.Security.ApprovalGatingTests.Sec057_Replayed_approval_proof_from_another_execution_is_refused_by_the_gateway_with_no_connector [157 ms]
Total tests: 22
     Passed: 22
```

## Approval-gating invariants

- **Each WriteHigh tool gated:** theory cases parameterized over all three code-defined WriteHigh tools (`billing.issue_refund`, `billing.apply_credit`, `billing.cancel_subscription`) assert that the orchestrator pauses in `AwaitingApproval` with exactly one `Pending` approval whose tool name, `WriteHigh` risk, canonical `ArgsHash`, tenant-TTL expiry and `[POL-050]` rule IDs match, zero gateway calls for the plan tool, a plan-phase `policy.decision` audit with `RequireApproval`/`POL-050` and an `approval.requested` audit, and that after an Approver decision the approved tool executes once with the approved arguments before pausing for the pending reply approval.
- **Cannot be disabled via settings or tool policy:** theory cases over all three WriteHigh tools run with permissive tenant settings (`auto_send_replies=true` for all categories, `four_eyes_required=false`, raised caps `refund_max_amount=10000`/`credit_max_amount=10000`, `refund_velocity_max_24h=100`, `auto_send_confidence_min=0.5`) and a tenant tool policy with `enabled=true`/`RequiresApprovalOverride=false`; each WriteHigh tool still pauses with the same `Pending` `[POL-050]` approval, zero plan-tool calls and a `RequireApproval`/`POL-050` plan audit. An existing fact also covers `RequiresApprovalOverride=false` for refunds.
- **Tampered arguments after approval refused:** `Sec056` resumes an approved refund with changed arguments and escalates `approval_hash_mismatch` with zero write tools.
- **Expired approval refused:** `Sec053` asserts the API decision returns 409, marks the approval `Expired`, audits `approval.expired`, enqueues resume and performs no write; the orchestrator resume escalates `approval_expired` with zero writes; the expiry job marks the approval `Expired` and escalates with zero writes.
- **Replayed approval refused:** `Sec054` asserts one-shot decision replay conflicts; `Sec057` asserts `ToolApprovalProof` binds execution, tool, args hash, status and expiry; the new real-`ToolGateway` case proves a proof from another execution is refused with `ApprovalRequired`/`POL-050`, a `tool.executed` audit row and zero connector construction (the factory throws if constructed).
- **Four-eyes enforced:** `Sec052` asserts the API blocks initiator approve/reject with 403, the orchestrator blocks a four-eyes violation on resume with zero writes, and webhook-initiated runs (null initiator) plus tenants with `four_eyes_required=false` are allowed.
- **Role enforcement:** `Sec051` asserts approval decision endpoints reject non-Approver roles.
- **Zero writes on refusal:** every tampered, expired, replayed, four-eyes-violating and rejected approval case asserts no write tool executes; the fail-closed recording gateway and PostgreSQL harness capture every call.

## Supporting evidence

- `evidence/2026-12-25/approval-gating-tests.log`
- `evidence/2026-12-25/approval-gating-checks.log`
- Tracker, API OpenAPI drift, and MockSystems OpenAPI drift checks passed. No production code changed in M4-S07.
