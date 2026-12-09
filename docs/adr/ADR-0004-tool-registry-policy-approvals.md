# ADR-0004 — Code-defined tool registry, policy engine, approvals bound to args hash

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
The agent must not execute arbitrary actions, and approvals must not be replayable or alterable.

## Decision
Tools are defined in code with schema and risk level. All calls go through one tool gateway. Policy rules have stable IDs. Approvals store a SHA-256 of canonical tool plus args and the action is re-validated at execution time.

## Consequences
Strong auditability and testability; adding a tool needs code change and tests.

## Revisit when
Customers need self-service tool definition; add a reviewed, sandboxed extension mechanism.
