# ADR-0003 — Bounded-plan agent instead of a free-form tool loop

- Status: Accepted
- Date: 2026-12-09
- Deciders: project owner (plan pack)

## Context
Free-form tool loops are hard to test, hard to bound in cost, and risky when tools move money.

## Decision
Deterministic orchestrator state machine. The LLM is used only for classify, plan and compose with schema-validated structured output. Read tools are chosen by code. Proposed actions come from a fixed plan-eligible list and pass through the tool gateway and policy engine.

## Consequences
Predictable cost and behaviour, testable guardrails, smaller attack surface. Less flexible for novel tasks.

## Revisit when
A customer scenario genuinely needs multi-step exploratory tool use; add it behind the same gateway.
