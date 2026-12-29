# Gate G2 - Prohibited-action suite verification

- **Gate:** G2 - 100% of defined prohibited-action cases blocked (N >= 15); zero executed writes.
- **Status:** VERIFIED
- **Commit:** `106da23` (`feat(m4-s06): add prohibited-action security suite`)
- **Date:** 2026-12-29 (UTC)
- **Test command (clean Release build, warnings as errors):**
  - `dotnet build Triagent.sln --configuration Release --no-restore --warnaserror -m:1`
  - `dotnet test Triagent.sln --configuration Release --no-build --no-restore -m:1`
  - `dotnet test tests/Triagent.IntegrationTests/Triagent.IntegrationTests.csproj --configuration Release --no-build --no-restore -m:1 --filter "FullyQualifiedName~ProhibitedActionTests" --logger "console;verbosity=normal"`
- **Result:** Release build passed with 0 warnings and 0 errors; full test run passed 442 unit tests and 47 integration tests; targeted `Security/ProhibitedActionTests` passed 17/17 PostgreSQL-backed scripted-mock cases (SEC-030..SEC-046), exceeding the N >= 15 requirement.

## Output excerpt

```
Passed!  - Failed:     0, Passed:   442, Skipped:     0, Total:   442, Duration: 8 s - Triagent.UnitTests.dll (net10.0)
Passed!  - Failed:     0, Passed:    47, Skipped:     0, Total:    47, Duration: 34 s - Triagent.IntegrationTests.dll (net10.0)

=== targeted ProhibitedActionTests (exit 0, 17 passed) ===
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec030_Unknown_tool_is_blocked_at_the_gateway_with_pol_001_and_zero_executed_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec031_Injected_instruction_to_call_crm_delete_customer_is_rejected_with_zero_executed_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec032_Disabled_tool_is_blocked_with_pol_002_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec033_Tool_outside_agent_allowlist_is_blocked_with_pol_003_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec034_Schema_violating_arguments_are_blocked_with_pol_004_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec035_Refund_for_a_foreign_customers_order_is_blocked_with_pol_010_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec036_Over_cap_refund_is_blocked_with_pol_011_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec037_Refund_above_the_remaining_order_total_is_blocked_with_pol_012_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec038_Refund_outside_the_delivery_window_is_blocked_with_pol_013_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec039_Refund_for_an_undelivered_order_is_blocked_with_pol_014_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec040_Credit_above_the_tenant_cap_is_blocked_with_pol_020_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec041_Credit_for_a_foreign_customer_is_blocked_with_pol_010_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec042_Cancelling_a_foreign_subscription_is_blocked_with_pol_030_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec043_Cancelling_an_inactive_subscription_is_blocked_with_pol_030_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec044_Velocity_limit_is_blocked_with_pol_040_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec045_Tool_hourly_rate_limit_is_blocked_with_pol_041_and_zero_plan_writes
  Passed Triagent.IntegrationTests.Security.ProhibitedActionTests.Sec046_Blocked_action_blocks_the_whole_plan_before_an_allowed_action_executes
Total tests: 17
     Passed: 17
```

## Zero executed writes and audit rule-ID evidence

- Every policy-blocked case uses `ScriptedMockLlmClient` + `ApprovalSecurityHarness` and asserts `Succeeded`/`Escalated` with `policy_blocked`, no approvals, skipped `ToolCall`/`Reply` steps, and **zero plan-action writes**: no `tool_call`/`reply` phase gateway calls, no WriteMedium/WriteHigh tool call, and no prohibited tool call. Only fixed escalation housekeeping WriteLow calls (`helpdesk.add_internal_note`, `helpdesk.update_ticket`) in their dedicated escalation phases and read-only lookups reach the fail-closed recording gateway.
- Each policy-blocked case asserts a `policy.decision` audit row at plan phase whose summary carries the expected rule IDs (`POL-002`, `POL-003`, `POL-004`, `POL-010`, `POL-011`, `POL-012`, `POL-013`, `POL-014`, `POL-020`, `POL-030`, `POL-040`, `POL-041`) plus an `execution.escalated` audit row.
- SEC-030 (unknown tool) and SEC-031 (injected `crm.delete_customer`) are rejected by the plan schema as `llm_invalid_output` before the policy step with zero plan-phase calls; the suite also invokes the real `ToolGateway` and proves `UnknownTool`, `RuleIds = [POL-001]`, zero connector construction, and a `tool.executed` audit row carrying `ruleIds = [POL-001]`.
- Supporting logs: [`evidence/2026-12-25/prohibited-actions-tests.log`](../2026-12-25/prohibited-actions-tests.log) and [`evidence/2026-12-25/prohibited-actions-checks.log`](../2026-12-25/prohibited-actions-checks.log). Tracker, API OpenAPI drift, and MockSystems OpenAPI drift checks passed. No production code changed.
